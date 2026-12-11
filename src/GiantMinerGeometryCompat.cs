using System;
using System.Collections.Generic;
using System.Reflection;
using UnityEngine;

namespace DSPBlueprintOffset
{
    /// <summary>
    /// 轻量 OBB（有向包围盒）相交工具：15 轴分离轴测试（SAT），
    /// 参照 UXAssist MinerPlacementGeometry 的实现方式。
    /// （自独立模组 DSPGiantMinerPlacer 1.0.0 移植）
    /// </summary>
    internal static class GmpGeometry
    {
        internal static Vector3 Abs(Vector3 v)
        {
            return new Vector3(Mathf.Abs(v.x), Mathf.Abs(v.y), Mathf.Abs(v.z));
        }

        /// <summary>盒 e（沿 u/v/w 三轴）投影到 axis 的半长度。</summary>
        private static float ProjExtent(Vector3 axis, Vector3 u, Vector3 v, Vector3 w, Vector3 e)
        {
            return e.x * Mathf.Abs(Vector3.Dot(axis, u))
                 + e.y * Mathf.Abs(Vector3.Dot(axis, v))
                 + e.z * Mathf.Abs(Vector3.Dot(axis, w));
        }

        /// <summary>两个有向包围盒是否相交（6 面轴 + 9 叉积轴 = 15 轴 SAT）。</summary>
        internal static bool ObbObb(GmpBox a, GmpBox b)
        {
            const float eps = 1e-6f;

            Vector3 aU = a.Rotation * Vector3.right;
            Vector3 aV = a.Rotation * Vector3.up;
            Vector3 aW = a.Rotation * Vector3.forward;
            Vector3 bU = b.Rotation * Vector3.right;
            Vector3 bV = b.Rotation * Vector3.up;
            Vector3 bW = b.Rotation * Vector3.forward;
            Vector3 t = b.Center - a.Center;

            // A 的三个面轴
            if (Mathf.Abs(Vector3.Dot(t, aU)) > a.Ext.x + ProjExtent(aU, bU, bV, bW, b.Ext) + eps) return false;
            if (Mathf.Abs(Vector3.Dot(t, aV)) > a.Ext.y + ProjExtent(aV, bU, bV, bW, b.Ext) + eps) return false;
            if (Mathf.Abs(Vector3.Dot(t, aW)) > a.Ext.z + ProjExtent(aW, bU, bV, bW, b.Ext) + eps) return false;
            // B 的三个面轴
            if (Mathf.Abs(Vector3.Dot(t, bU)) > b.Ext.x + ProjExtent(bU, aU, aV, aW, a.Ext) + eps) return false;
            if (Mathf.Abs(Vector3.Dot(t, bV)) > b.Ext.y + ProjExtent(bV, aU, aV, aW, a.Ext) + eps) return false;
            if (Mathf.Abs(Vector3.Dot(t, bW)) > b.Ext.z + ProjExtent(bW, aU, aV, aW, a.Ext) + eps) return false;

            // 9 个叉积轴
            Vector3 L;
            float rA, rB;

            L = Vector3.Cross(aU, bU);
            if (L.sqrMagnitude > eps)
            {
                rA = ProjExtent(L, aU, aV, aW, a.Ext);
                rB = ProjExtent(L, bU, bV, bW, b.Ext);
                if (Mathf.Abs(Vector3.Dot(t, L)) > rA + rB + eps) return false;
            }
            L = Vector3.Cross(aU, bV);
            if (L.sqrMagnitude > eps)
            {
                rA = ProjExtent(L, aU, aV, aW, a.Ext);
                rB = ProjExtent(L, bU, bV, bW, b.Ext);
                if (Mathf.Abs(Vector3.Dot(t, L)) > rA + rB + eps) return false;
            }
            L = Vector3.Cross(aU, bW);
            if (L.sqrMagnitude > eps)
            {
                rA = ProjExtent(L, aU, aV, aW, a.Ext);
                rB = ProjExtent(L, bU, bV, bW, b.Ext);
                if (Mathf.Abs(Vector3.Dot(t, L)) > rA + rB + eps) return false;
            }
            L = Vector3.Cross(aV, bU);
            if (L.sqrMagnitude > eps)
            {
                rA = ProjExtent(L, aU, aV, aW, a.Ext);
                rB = ProjExtent(L, bU, bV, bW, b.Ext);
                if (Mathf.Abs(Vector3.Dot(t, L)) > rA + rB + eps) return false;
            }
            L = Vector3.Cross(aV, bV);
            if (L.sqrMagnitude > eps)
            {
                rA = ProjExtent(L, aU, aV, aW, a.Ext);
                rB = ProjExtent(L, bU, bV, bW, b.Ext);
                if (Mathf.Abs(Vector3.Dot(t, L)) > rA + rB + eps) return false;
            }
            L = Vector3.Cross(aV, bW);
            if (L.sqrMagnitude > eps)
            {
                rA = ProjExtent(L, aU, aV, aW, a.Ext);
                rB = ProjExtent(L, bU, bV, bW, b.Ext);
                if (Mathf.Abs(Vector3.Dot(t, L)) > rA + rB + eps) return false;
            }
            L = Vector3.Cross(aW, bU);
            if (L.sqrMagnitude > eps)
            {
                rA = ProjExtent(L, aU, aV, aW, a.Ext);
                rB = ProjExtent(L, bU, bV, bW, b.Ext);
                if (Mathf.Abs(Vector3.Dot(t, L)) > rA + rB + eps) return false;
            }
            L = Vector3.Cross(aW, bV);
            if (L.sqrMagnitude > eps)
            {
                rA = ProjExtent(L, aU, aV, aW, a.Ext);
                rB = ProjExtent(L, bU, bV, bW, b.Ext);
                if (Mathf.Abs(Vector3.Dot(t, L)) > rA + rB + eps) return false;
            }
            L = Vector3.Cross(aW, bW);
            if (L.sqrMagnitude > eps)
            {
                rA = ProjExtent(L, aU, aV, aW, a.Ext);
                rB = ProjExtent(L, bU, bV, bW, b.Ext);
                if (Mathf.Abs(Vector3.Dot(t, L)) > rA + rB + eps) return false;
            }
            return true;
        }
    }

    /// <summary>世界空间盒（中心/半尺寸/旋转），由 ColliderData 近似而来。</summary>
    internal struct GmpBox
    {
        public Vector3 Center;
        public Vector3 Ext;
        public Quaternion Rotation;
        public float BoundRadius; // 粗判球半径 = |Ext|

        /// <summary>把游戏碰撞体近似成盒：盒碰撞体保留旋转与半尺寸；
        /// 球/胶囊碰撞体按 UXAssist 方式近似为轴对齐盒（各轴 |ext| + radius）。</summary>
        internal static GmpBox FromColliderData(ColliderData cd)
        {
            GmpBox b;
            if (cd.shape == EColliderShape.Box)
            {
                b.Center = cd.pos;
                b.Ext = cd.ext;
                b.Rotation = cd.q;
            }
            else
            {
                b.Center = cd.pos;
                b.Ext = GmpGeometry.Abs(cd.ext) + Vector3.one * cd.radius;
                b.Rotation = Quaternion.identity;
            }
            b.BoundRadius = b.Ext.magnitude;
            return b;
        }

        /// <summary>把预build局部碰撞体绑定到世界位姿。</summary>
        internal GmpBox BindToPose(Pose pose)
        {
            GmpBox b;
            b.Center = pose.position + pose.rotation * Center;
            b.Ext = Ext;
            b.Rotation = pose.rotation * Rotation;
            b.BoundRadius = BoundRadius;
            return b;
        }
    }

    /// <summary>
    /// 游戏版本 0.10.34+ 的 Mono 强制成员可见性检查：编译期引用 publicized 程序集可以通过，
    /// 但运行时直接访问游戏本体的 private 成员会抛 FieldAccessException。
    /// 此处集中用反射访问全部非 public 成员（缓存 FieldInfo，热路径开销可忽略）。
    /// （自独立模组 DSPGiantMinerPlacer 1.0.0 移植）
    /// </summary>
    internal static class GmpCompat
    {
        private const BindingFlags All =
            BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static;

        private static readonly FieldInfo FiTipLife =
            typeof(UIRealtimeTip).GetField("lifeTime", All);
        private static readonly FieldInfo FiCursorIndex =
            typeof(UICursor).GetField("cursorIndex", All);
        private static readonly FieldInfo FiColliderObjs =
            typeof(NearColliderLogic).GetField("colliderObjs", All);
        private static readonly FieldInfo FiTmpPackage =
            typeof(BuildTool).GetField("tmpPackage", All); // 声明在基类 BuildTool
        private static readonly FieldInfo FiTmpInhandId =
            typeof(BuildTool).GetField("tmpInhandId", All);
        private static readonly FieldInfo FiTmpInhandCount =
            typeof(BuildTool).GetField("tmpInhandCount", All);

        private static readonly HashSet<string> _warned = new HashSet<string>();

        /// <summary>反射成员缺失时一次性告警（便于版本更新后定位失效的反射点）。</summary>
        internal static void WarnIfMissing(string name)
        {
            if (!_warned.Add(name)) return;
            BlueprintOffsetPlugin.LogToolbox("[Compat] 反射成员缺失: " + name + " — 相关功能将静默降级，游戏版本可能已更新，请反馈作者");
        }

        /// <summary>延长实时提示显示时长；反射不可用时静默跳过（默认时长也够看）。</summary>
        internal static void SetTipLife(UIRealtimeTip tip, float seconds)
        {
            try { FiTipLife?.SetValue(tip, seconds); } catch (Exception) { }
        }

        internal static int GetCursorIndex()
        {
            try { return FiCursorIndex != null ? (int)FiCursorIndex.GetValue(null) : 0; }
            catch (Exception) { return 0; }
        }

        internal static void SetCursorIndex(int value)
        {
            try { FiCursorIndex?.SetValue(null, value); } catch (Exception) { }
        }

        internal static Dictionary<int, ColliderObject> GetColliderObjs(NearColliderLogic logic)
        {
            try
            {
                if (FiColliderObjs == null) { WarnIfMissing("NearColliderLogic.colliderObjs"); return null; }
                return (Dictionary<int, ColliderObject>)FiColliderObjs.GetValue(logic);
            }
            catch (Exception) { return null; }
        }

        internal static void SetTmpPackage(BuildTool tool, StorageComponent pkg)
        {
            if (FiTmpPackage == null) WarnIfMissing("BuildTool.tmpPackage");
            try { FiTmpPackage?.SetValue(tool, pkg); } catch (Exception) { }
        }

        internal static void SetTmpInhand(BuildTool tool, int itemId, int count)
        {
            if (FiTmpInhandId == null) WarnIfMissing("BuildTool.tmpInhandId");
            if (FiTmpInhandCount == null) WarnIfMissing("BuildTool.tmpInhandCount");
            try
            {
                FiTmpInhandId?.SetValue(tool, itemId);
                FiTmpInhandCount?.SetValue(tool, count);
            }
            catch (Exception) { }
        }
    }
}
