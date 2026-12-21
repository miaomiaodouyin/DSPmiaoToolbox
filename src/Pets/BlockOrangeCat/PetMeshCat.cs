// ✅<猫宠物·精致模型> 运行时 OBJ 网格加载器（无需 Unity Editor/AssetBundle）
// PetMeshCat.Load(dir) → 从目录读 petcat.obj + petcat.png 建 Mesh GameObject；
// 解析 v/vt/f（多边形面自动扇形三角化，UV 拐角展开），包围盒归一化到目标高度。
// 文件缺失/解析失败返回 null（调用方回退方块猫）。
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using UnityEngine;

namespace DSPBlueprintOffset
{
    public static class PetMeshCat
    {
        public const string ObjFile = "petcat.obj";
        public const string TexFile = "petcat.png";
        public static string LastError = "not-called"; // 诊断：最后一次失败原因

        /// <summary>加载 OBJ+贴图并构建猫 GameObject。返回 null 表示失败回退方块猫。</summary>
        public static GameObject Load(string dir, float targetHeight)
        {
            try
            {
                LastError = "called";
                string objPath = Path.Combine(dir, ObjFile);
                string texPath = Path.Combine(dir, TexFile);
                if (!File.Exists(objPath)) { LastError = "obj-missing:" + objPath; return null; }

                Vector3[] verts;
                Vector2[] uvs;
                int[] tris;
                if (!ParseObj(objPath, out verts, out uvs, out tris)) { LastError = "parse-failed"; return null; }
                if (verts.Length == 0 || tris.Length < 3) { LastError = "empty-mesh"; return null; }

                var go = new GameObject("catMesh");
                var mf = go.AddComponent<MeshFilter>();
                mf.sharedMesh = BuildMesh(verts, uvs, tris);
                var mr = go.AddComponent<MeshRenderer>();
                Shader shader = Shader.Find("Standard");
                if (shader == null) shader = Shader.Find("Mobile/Diffuse");
                if (shader == null) shader = Shader.Find("Diffuse");
                var mat = new Material(shader);
                if (File.Exists(texPath))
                {
                    var tex = new Texture2D(2, 2, TextureFormat.RGBA32, false);
                    tex.LoadImage(File.ReadAllBytes(texPath)); // PNG/JPG 直接解码
                    tex.filterMode = FilterMode.Bilinear;
                    mat.mainTexture = tex;
                }
                mat.color = Color.white;
                mr.sharedMaterial = mat;
                Normalize(go, targetHeight);
                LastError = "ok";
                return go;
            }
            catch (Exception ex)
            {
                LastError = "exception:" + ex.GetType().Name + ":" + ex.Message;
                return null; // 任何失败回退方块猫
            }
        }

        private static Mesh BuildMesh(Vector3[] verts, Vector2[] uvs, int[] tris)
        {
            var mesh = new Mesh();
            mesh.indexFormat = verts.Length > 65000
                ? UnityEngine.Rendering.IndexFormat.UInt32
                : UnityEngine.Rendering.IndexFormat.UInt16;
            mesh.vertices = verts;
            if (uvs != null && uvs.Length == verts.Length) mesh.uv = uvs;
            mesh.triangles = tris;
            mesh.RecalculateNormals();
            mesh.RecalculateBounds();
            return mesh;
        }

        /// <summary>等比缩放到目标高度；包围盒底面落在局部 y=0、xz 居中（爪底=原点，与方块猫一致）。</summary>
        private static void Normalize(GameObject go, float targetHeight)
        {
            var rends = go.GetComponentsInChildren<MeshRenderer>();
            if (rends.Length == 0) return;
            Bounds b = rends[0].bounds;
            for (int i = 1; i < rends.Length; i++) b.Encapsulate(rends[i].bounds);
            float size = Mathf.Max(b.size.y, 0.001f);
            go.transform.localScale = Vector3.one * (targetHeight / size);
            // 缩放后再取一次包围盒：底面贴 y=0，xz 居中
            b = rends[0].bounds;
            for (int i = 1; i < rends.Length; i++) b.Encapsulate(rends[i].bounds);
            Vector3 p = go.transform.position;
            go.transform.position = new Vector3(p.x - b.center.x, p.y - b.min.y, p.z - b.center.z);
        }

        /// <summary>极简 OBJ 解析：v/vt/f，f 支持多边形与 v|v/vt|v/vt/vn 索引格式，扇形三角化 + UV 拐角展开。</summary>
        private static bool ParseObj(string path, out Vector3[] verts, out Vector2[] uvs, out int[] tris)
        {
            var vList = new List<Vector3>(4096);
            var tList = new List<Vector2>(4096);
            var corners = new List<int>(8192);   // 展开后的顶点索引序列
            var cornerUv = new List<Vector2>(8192);
            bool anyUv = false;

            foreach (string line0 in File.ReadLines(path))
            {
                string line = line0.Trim();
                if (line.Length == 0 || line.StartsWith("#")) continue;
                if (line.StartsWith("v "))
                {
                    var s = line.Substring(2).Trim().Split(' ');
                    vList.Add(new Vector3(F(s[0]), F(s[1]), s.Length > 2 ? F(s[2]) : 0f));
                }
                else if (line.StartsWith("vt "))
                {
                    var s = line.Substring(3).Trim().Split(' ');
                    tList.Add(new Vector2(F(s[0]), s.Length > 1 ? F(s[1]) : 0f));
                }
                else if (line.StartsWith("f "))
                {
                    var parts = line.Substring(2).Trim().Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
                    var fv = new int[parts.Length];
                    var ft = new int[parts.Length];
                    for (int i = 0; i < parts.Length; i++)
                    {
                        string[] seg = parts[i].Split('/');
                        int vi = int.Parse(seg[0], CultureInfo.InvariantCulture);
                        fv[i] = vi < 0 ? vList.Count + vi : vi - 1;
                        ft[i] = -1;
                        if (seg.Length > 1 && seg[1].Length > 0)
                        {
                            int ti = int.Parse(seg[1], CultureInfo.InvariantCulture);
                            ft[i] = ti < 0 ? tList.Count + ti : ti - 1;
                            anyUv = true;
                        }
                    }
                    for (int i = 2; i < parts.Length; i++)
                    {
                        PushCorner(corners, cornerUv, tList, fv[0], ft[0]);
                        PushCorner(corners, cornerUv, tList, fv[i - 1], ft[i - 1]);
                        PushCorner(corners, cornerUv, tList, fv[i], ft[i]);
                    }
                }
            }

            if (corners.Count < 3) { verts = null; uvs = null; tris = null; return false; }

            if (anyUv)
            {
                // 按拐角展开重建顶点数组：verts[k] 对应 corners[k]
                verts = new Vector3[corners.Count];
                for (int k = 0; k < corners.Count; k++) verts[k] = vList[corners[k]];
                uvs = cornerUv.ToArray();
                tris = new int[corners.Count];
                for (int k = 0; k < corners.Count; k++) tris[k] = k;
            }
            else
            {
                verts = vList.ToArray();
                uvs = null;
                tris = corners.ToArray();
            }
            return true;
        }

        private static void PushCorner(List<int> corners, List<Vector2> cornerUv, List<Vector2> tList, int vi, int ti)
        {
            corners.Add(vi);
            cornerUv.Add(ti >= 0 && ti < tList.Count ? tList[ti] : Vector2.zero);
        }

        private static float F(string s)
        {
            float f;
            return float.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out f) ? f : 0f;
        }
    }
}
