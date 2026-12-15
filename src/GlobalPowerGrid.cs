namespace DSPBlueprintOffset
{
    /// <summary>
    /// 4.4.9 全局后置电网协调器。
    /// 原则：先把矿机/油井印章全部摆好，再对「全星球矿机 + 油井电力感应塔」统一算最少卫星配电站并中继成一张网。
    /// 各摆放 job（大矿机 / 油井）置 DeferGrid=true 只摆本体；摆放启动时 Request() 挂起电网请求；
    /// 本协调器在每帧 LateTick 里等所有摆放 job 结束后，启动一个 GridOnly 的全局电网 job 统一求解。
    /// 这样避免「油井先连网、大矿机再连网」的两次局部最优叠加，得到全局最少配电站。
    /// </summary>
    internal static class GlobalPowerGrid
    {
        private static bool _pending;

        /// <summary>摆放任务启动时调用，挂起「摆完后统一算电网」请求。</summary>
        public static void Request() { _pending = true; }

        /// <summary>测试/状态用：无挂起请求且无任何摆放/电网 job 在跑 = 全局电网已收尾。</summary>
        public static bool IsIdle
        {
            get { return !_pending && !GiantMinerPlacerFeature.IsRunning && !OilBlueprintPlacerFeature.IsRunning; }
        }

        /// <summary>主线程 LateUpdate 调用（在各摆放 feature 的 LateTick 之后）。</summary>
        public static void LateTick()
        {
            if (!_pending) return;
            // 等所有摆放 job 结束（矿机/油井本体落地、感应塔就位），电网锚点才齐全。
            if (GiantMinerPlacerFeature.IsRunning || OilBlueprintPlacerFeature.IsRunning) return;
            if (!GameMain.isRunning || GameMain.data == null || GameMain.localPlanet == null) { _pending = false; return; }
            _pending = false;
            GiantMinerPlacerFeature.StartGridOnly();
        }
    }
}