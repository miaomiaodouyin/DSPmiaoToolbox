// StrangeCube.cs —— 宠物「奇异方块」注册入口（宠物包：模型加载 + 行为 + 专属配置 全部在本目录）
// 模型：游戏原版装饰资产 Prefab（Vegetation/Decoration/Prefabs/strange-cube），
//       运行时由 StrangeCubePet 通过 Resources.Load 直接取用，模组不打包/不分发游戏文件。
// 本目录 = 奇异方块的一切（StrangeCubePet：模型加载/着色器/行为状态机/动画 + 专属 cfg）；
// 框架（PetCatalog/PetUi/PetHotkey）不感知本类；Id 写进 cfg「宠物/切换 当前」，勿改。
using BepInEx.Configuration;
using UnityEngine;

namespace DSPBlueprintOffset
{
    internal static class StrangeCube
    {
        public const string Id = "strangecube";
        public const string DisplayName = "奇异方块";
        public const string Desc = "来自妙妙星系的顶级科技产物，能够帮助挖掘-建设-防御。";
        public const string DisplayNameEn = "Strange Cube";
        public const string DescEn = "A marvel of Miaomiao-galaxy technology that helps with mining, building and defense.";
        private static bool _registered;

        /// <summary>启动时注册奇异方块（幂等）：先绑专属配置，再登记到宠物目录（排在方块大橘之后）。</summary>
        internal static void Register(ConfigFile cfg, BepInEx.Logging.ManualLogSource log)
        {
            if (_registered) return;
            _registered = true;
            StrangeCubePet.Log = log;   // 异常留痕
            StrangeCubePet.Init(cfg);   // 专属配置：大小/侧向间距/后向间距/瞬移距离/表演频率
            StrangeCubeAssist.Log = log;
            StrangeCubeAssist.Init(cfg); // 玩法功能：协助建设 / 协助采矿
            StrangeCubeCombat.Log = log;
            StrangeCubeCombat.Init(cfg, log); // 玩法功能：战斗还击（黑雾攻击机甲时自动反击，攻击时变红）
            MultiplayerGate.Init(cfg); // 联机安全门：非主机只显示宠物不写权威数据
            PetCatalog.Register(new PetEntry
            {
                Id = Id,
                Name = DisplayName,
                Desc = Desc,
                NameEn = DisplayNameEn,
                DescEn = DescEn,
                Create = Create,
            });
        }

        /// <summary>工厂：创建奇异方块对象（StrangeCubePet 负责加载模型并驱动悬浮/自转/盘旋行为）。</summary>
        private static GameObject Create()
        {
            GameObject go = new GameObject("Pet_StrangeCube");
            go.AddComponent<StrangeCubePet>();
            go.AddComponent<StrangeCubeAssist>(); // 玩法功能：建设协助 + 协助采矿
            return go;
        }
    }
}
