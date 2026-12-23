// PetCatalog.cs —— 宠物框架：总开关 + 宠物注册表 + 切换/生命周期（与具体宠物实现完全隔离）
// 边界：
//   本文件（及 PetUi/PetHotkey）= 通用框架：只认 PetEntry{Id,Name,Desc,Create}，
//   不引用任何具体宠物类型；每只宠物 = 自己的模型 + 自己的行为 + 自己的配置，放在各自目录里
//   （例：Pets\BlockOrangeCat\ = 方块大橘），启动时各自 Register 进本目录。
// 生命周期：
//   选中宠物 id → 销毁当前宠物对象 → 调用选中条目的 Create() 新建对象（= 加载该宠物的行为/模型）。
//   总开关关闭 → 销毁当前宠物且不创建任何宠物；重新开启 → 按当前选择重建。
//   切换不同宠物 = 卸载旧行为/模型 + 加载新行为/模型，互不干扰。
// 扩展新宠物（以后）：
//   1) 新建 src\Pets\PetXxx\：模型/行为组件 + 一个静态 Register(cfg, log)：绑定专属 cfg →
//      PetCatalog.Register(new PetEntry { Id="xxx", Name="…", Desc="…", Create=() => { var go = new GameObject("Pet_Xxx"); go.AddComponent<XxxBehaviour>(); return go; } });
//   2) 插件入口 Awake 里调用 Xxx.Register(Config, Logger)；
//   面板自动出现该行（排在预留空位之前），点击即卸载旧宠物、加载新宠物。
using System;
using System.Collections.Generic;
using BepInEx.Configuration;
using UnityEngine;

namespace DSPBlueprintOffset
{
    internal sealed class PetEntry
    {
        public string Id;                 // 稳定 ID（写进 cfg，勿改）
        public string Name;               // 面板显示名（中文）
        public string Desc;               // 一句话说明（中文）
        public string NameEn;             // 面板显示名（英文；空 = 用中文）
        public string DescEn;             // 一句话说明（英文；空 = 用中文）
        public Func<GameObject> Create;   // 创建该宠物的根节点（含它的模型+行为组件）；框架负责 DontDestroyOnLoad 与销毁

        /// <summary>按当前游戏语言返回显示名。</summary>
        public string DispName { get { return L10n.T(Name, string.IsNullOrEmpty(NameEn) ? Name : NameEn); } }
        /// <summary>按当前游戏语言返回说明。</summary>
        public string DispDesc { get { return L10n.T(Desc, string.IsNullOrEmpty(DescEn) ? Desc : DescEn); } }
    }

    internal static class PetCatalog
    {
        private static readonly List<PetEntry> _entries = new List<PetEntry>(4);
        private static ConfigEntry<bool> _enabled;     // 总开关（cfg「猫宠物/PetCat 启用」，与配置编辑器同一项）
        private static ConfigEntry<string> _current;   // 当前宠物 id
        private static GameObject _activeGo;
        private static string _activeId = "";
        private static bool _started;
        private static bool _sailHidden;   // 航行模式（player.sailing，含行星内起飞/星际）由框架层隐藏根对象

        internal static string LastError = "ok";

        /// <summary>是否因为航行模式被框架隐藏（诊断/仿真用）。</summary>
        internal static bool HiddenBySailing { get { return _sailHidden; } }

        internal static IList<PetEntry> Entries { get { return _entries; } }

        /// <summary>当前实际在场景里的宠物对象（总开关关 / 无注册项时 null）。</summary>
        internal static GameObject ActiveObject { get { return _activeGo; } }
        internal static string ActiveId { get { return _activeId; } }

        /// <summary>总开关：宠物系统启用/关闭。</summary>
        internal static bool SystemEnabled
        {
            get { return _enabled == null || _enabled.Value; }
            set { if (_enabled != null && _enabled.Value != value) _enabled.Value = value; }
        }

        /// <summary>当前选择的宠物 id：cfg 值有效则用它，否则取列表第一个（默认方块大橘）；列表空则 ""。</summary>
        internal static string CurrentId
        {
            get
            {
                string v = _current != null ? _current.Value : null;
                if (!string.IsNullOrEmpty(v) && Find(v) != null) return v;
                return _entries.Count > 0 ? _entries[0].Id : "";
            }
        }

        internal static void Init(ConfigFile cfg)
        {
            _enabled = cfg.Bind("猫宠物/PetCat", "启用", true,
                "宠物系统总开关：true（默认）= 启用；false = 关闭（卸载/不加载任何宠物）。即时生效；工具箱「宠物」页签的总开关也写这里。");
            _current = cfg.Bind("宠物/切换", "当前", "",
                "当前选中的宠物 id（留空 = 列表第一个，即方块大橘 blockcat）。工具箱「宠物」页签切换时自动写入，一般不用手改。");
        }

        /// <summary>注册一只宠物（同 ID 覆盖）。启动阶段只登记；运行期注册/覆盖时若正好选中它则立即加载。</summary>
        internal static void Register(PetEntry e)
        {
            if (e == null || string.IsNullOrEmpty(e.Id)) return;
            for (int i = 0; i < _entries.Count; i++)
            {
                if (_entries[i].Id != e.Id) continue;
                _entries[i] = e;
                if (_started && SystemEnabled && CurrentId == e.Id) Apply(e.Id);
                PetUi.RefreshIfOpen();
                return;
            }
            _entries.Add(e);
            if (_started && SystemEnabled && _activeGo == null && CurrentId == e.Id) Apply(e.Id);
            PetUi.RefreshIfOpen();
        }

        internal static PetEntry Find(string id)
        {
            if (string.IsNullOrEmpty(id)) return null;
            for (int i = 0; i < _entries.Count; i++)
                if (_entries[i].Id == id) return _entries[i];
            return null;
        }

        internal static string DisplayName(string id)
        {
            PetEntry e = Find(id);
            if (e != null && !string.IsNullOrEmpty(e.Name)) return e.DispName;
            return string.IsNullOrEmpty(id) ? "" : id;
        }

        /// <summary>启动时按 cfg 恢复上次选择（陈旧/空的 id 自动落到默认项并回写 cfg）。</summary>
        internal static void ApplySaved()
        {
            _started = true;
            string id = CurrentId;
            if (_current != null && _current.Value != id) _current.Value = id;
            Apply(id);
        }

        /// <summary>选择宠物：写 cfg + 卸载旧宠物、加载新宠物（同 id 已加载则只同步 cfg）。</summary>
        internal static void Select(string id)
        {
            PetEntry e = Find(id);
            if (e == null)
            {
                LastError = "unknown-id:" + id;
                return;
            }
            if (_current != null && _current.Value != id) _current.Value = id;
            if (SystemEnabled && _activeGo != null && _activeId == id)
            {
                LastError = "ok";   // 已经是当前宠物：无需重建
                PetUi.RefreshIfOpen();
                return;
            }
            Apply(id);
            PetUi.RefreshIfOpen();
        }

        /// <summary>总开关：启用/关闭宠物系统（写 cfg「启用」+ 卸载或重建当前宠物）。</summary>
        internal static void SetSystemEnabled(bool on)
        {
            try
            {
                SystemEnabled = on;
                Apply(CurrentId);
                LastError = "ok";
            }
            catch (Exception ex)
            {
                LastError = "sys-ex:" + ex.GetType().Name + ":" + ex.Message;
            }
            PetUi.RefreshIfOpen();
        }

        /// <summary>让位用：卸掉当前宠物但不改写 cfg（独立版 DSPMiaoPet 在装时工具箱侧整体休眠）。</summary>
        internal static void UnloadActive()
        {
            try { DestroyActive(); }
            catch (Exception) { }
            _activeId = "";
            LastError = "ok";
        }

        /// <summary>强制重载当前宠物（同 id 选择会早退，故模型文件变更等需要重建时走这里）。</summary>
        internal static void ReloadActive()
        {
            if (string.IsNullOrEmpty(_activeId) && _entries.Count == 0) return;
            Apply(CurrentId);
        }

        /// <summary>按 id 重新加载宠物：先销毁当前宠物对象（卸载它的行为/模型），再创建选中宠物的对象。</summary>
        private static void Apply(string id)
        {
            DestroyActive();

            if (!SystemEnabled)
            {
                LastError = "ok";   // 总开关关闭：不加载任何宠物
                return;
            }
            if (_entries.Count == 0)
            {
                LastError = "no-pets";
                return;
            }

            PetEntry e = Find(id);
            if (e == null) e = _entries[0];      // 无效/空 id 回退默认（列表第一个）
            if (e.Create == null)
            {
                LastError = "no-factory:" + e.Id;
                return;
            }
            try
            {
                GameObject go = e.Create();
                if (go == null)
                {
                    LastError = "create-null:" + e.Id;
                    return;
                }
                UnityEngine.Object.DontDestroyOnLoad(go);
                _activeGo = go;
                _activeId = e.Id;
                _sailHidden = false;
                LastError = "ok";
                TickVisibility();   // 若创建时已在航行模式（sailing），立即隐藏
            }
            catch (Exception ex)
            {
                DestroyActive();
                LastError = "create-ex:" + e.Id + ":" + ex.GetType().Name + ":" + ex.Message;
            }
        }

        private static void DestroyActive()
        {
            if (_activeGo != null)
            {
                try { UnityEngine.Object.Destroy(_activeGo); } catch { }
            }
            _activeGo = null;
            _activeId = "";
            _sailHidden = false;
        }

        /// <summary>
        /// 需求2：航行模式隐藏宠物（框架层统一处理，所有宠物生效）。
        /// player.sailing（movementState &gt;= EMovementState.Sail，包含行星内航行与星际航行）为真时
        /// 把当前宠物根对象 SetActive(false) 并记录标记；落地/退出航行后只恢复由本方法隐藏的对象。
        /// 宠物自身对 localPlanet==null 的隐藏逻辑保留不动（双重兜底）。
        /// </summary>
        internal static void TickVisibility()
        {
            try
            {
                if (_activeGo == null)
                {
                    _sailHidden = false;
                    // 自愈：宠物根对象若被游戏侧连带销毁（如旧版本把根挂到星球下、星球卸载时一起没了），
                    // 落地恢复时对象已不存在 → 按 _activeId 自动重建，避免「航行结束降落后宠物不再出现」。
                    if (!string.IsNullOrEmpty(_activeId) && SystemEnabled)
                    {
                        LastError = "resurrect:" + _activeId;
                        Apply(_activeId);
                    }
                    return;
                }
                Player p = GameMain.mainPlayer;
                bool sailing = false;
                try { sailing = p != null && p.sailing; } catch (Exception) { sailing = false; }
                if (sailing)
                {
                    if (!_sailHidden && _activeGo != null && _activeGo.activeSelf)
                    {
                        _activeGo.SetActive(false);
                        _sailHidden = true;
                    }
                }
                else if (_sailHidden)
                {
                    _sailHidden = false;
                    if (_activeGo != null && !_activeGo.activeSelf) _activeGo.SetActive(true);
                }
            }
            catch (Exception ex)
            {
                LastError = "vis-ex:" + ex.GetType().Name + ":" + ex.Message;
            }
        }
    }
}
