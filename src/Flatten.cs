using System.Collections.Generic;
using UnityEngine;

namespace TropicBeltSpacing
{
    /// <summary>
    /// 自动拉平（保守版）：
    ///  只对「整条都是传送带、且整体接近竖直」的路径做一件事 —— 清除 tilt（带面水平），
    ///  避免带面翻转。
    ///
    ///  刻意**不再改动位置与朝向**：
    ///    · 位置：竖直方向已经由 Spacing/SkipVertical 交给原版（原版竖直带本来就是笔直的一条），
    ///      本模组再插点或改点会把本来笔直的带子弄成歪歪扭扭的；
    ///    · 朝向(lrot)：每个带子的朝向必须与它自己那一段的几何一致，统一成同一个朝向反而会让
    ///      爬坡带看起来扭曲。
    ///  所以这里只做最安全的一步：把 tilt 归零。
    /// </summary>
    internal static class Flatten
    {
        public static void Apply(BuildTool_Path tool)
        {
            if (!ModConfig.EnableFlatten.Value || tool == null) { return; }
            if (!ModConfig.ClearTilt.Value) { return; }

            List<BuildPreview> bps = tool.buildPreviews;
            if (bps == null) { return; }
            int count = bps.Count;
            if (count < 2) { return; }

            // 只处理「整条都是传送带」的路径，避免影响其它建造
            for (int i = 0; i < count; i++)
            {
                BuildPreview bp = bps[i];
                if (bp == null || bp.desc == null || !bp.desc.isBelt) { return; }
            }

            Vector3 p0 = bps[0].lpos;
            Vector3 p1 = bps[count - 1].lpos;
            float altLevels = Mathf.Abs(p1.magnitude - p0.magnitude) / PlanetGrid.kAltGrid;
            bool nearVertical = tool.forceVertical ||
                (Vector3.Angle(p0, p1) <= ModConfig.VerticalAngleTolerance.Value &&
                 altLevels >= ModConfig.VerticalMinHeightCells.Value);
            if (!nearVertical) { return; }

            for (int i = 0; i < count; i++) { bps[i].tilt = 0f; }
        }
    }
}
