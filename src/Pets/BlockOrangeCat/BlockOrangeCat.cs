// BlockOrangeCat.cs —— 宠物「方块大橘」注册入口（宠物包：模型 + 行为 + 配置 全部在本目录）
// 职责边界：
//   本目录 = 方块大橘的一切（MechaPetCat 模型/状态机/动画、CatBrain 行为大脑、PetMeshCat 网格猫加载、专属 cfg）。
//   框架（PetCatalog/PetUi/PetHotkey）不感知猫；本类只做两件事：
//     1. Register(cfg)：绑定方块大橘专属配置，并把「模型+行为」工厂交给 PetCatalog。
//     2. Create()：框架选中方块大橘时调用，返回承载 MechaPetCat 的 GameObject（框架负责生命周期）。
// Id 会写进 cfg「宠物/切换 当前」，勿改。
using BepInEx.Configuration;
using UnityEngine;

namespace DSPBlueprintOffset
{
    internal static class BlockOrangeCat
    {
        public const string Id = "blockcat";
        public const string DisplayName = "方块大橘";
        public const string Desc = "一只呆猫，啥也不干，据说是模组开发者的恶趣味。";
        public const string DisplayNameEn = "Block Orange Cat";
        public const string DescEn = "A ditzy cat that does nothing at all — supposedly the developer's little joke.";
        private static bool _registered;

        /// <summary>启动时注册方块大橘（幂等）：先绑专属配置，再登记到宠物目录（排第一 = 默认宠物）。</summary>
        internal static void Register(ConfigFile cfg, BepInEx.Logging.ManualLogSource log)
        {
            if (_registered) return;
            _registered = true;
            MechaPetCat.Log = log;                 // 异常留痕（旧版静默吞异常）
            MechaPetCat.Init(cfg);                 // 方块大橘专属配置：大小/侧向间距/后向间距/瞬移距离/表演频率/精致模型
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

        /// <summary>工厂：创建方块大橘对象（MechaPetCat 组件加载它的模型并驱动它的行为状态机）。</summary>
        private static GameObject Create()
        {
            GameObject go = new GameObject("Pet_BlockOrangeCat");
            go.AddComponent<MechaPetCat>();
            return go;
        }
    }
}
