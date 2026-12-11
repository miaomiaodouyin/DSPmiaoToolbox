using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using UnityEngine;

namespace TropicBeltSpacing
{
    /// <summary>
    /// 回归线分带表。
    ///
    /// 戴森球计划里所有岩质行星的表面网格完全相同，网格疏密变化的界线（游戏内部就叫 "tropic"/回归线）
    /// 位于以下纬度（度）：0（赤道）、28.8、46.8、55.8、64.8、70.2、75.6、79.2、82.8、84.6、86.4、88.2、90。
    /// 相邻两条界线之间就是一个"带"，本模组按带给出传送带节点间距（1.6 格 ~ 1.8 格）。
    /// </summary>
    internal static class TropicBands
    {
        public static readonly float[] DefaultLatitudes =
        {
            0f, 28.8f, 46.8f, 55.8f, 64.8f, 70.2f, 75.6f, 79.2f, 82.8f, 84.6f, 86.4f, 88.2f, 90f
        };

        private static float[] _latitudes = (float[])DefaultLatitudes.Clone();
        private static float[] _perBand;
        private static float _equatorCells = 1.8f;
        private static float _polarCells = 1.6f;
        private static string _warning = string.Empty;

        /// <summary>1 格（赤道）= 2π * 200 / 1000 = 1.256637 m，与原版网格常量一致。</summary>
        public const float EquatorCellMeters = 1.2566371f;

        public static float[] Latitudes { get { return _latitudes; } }
        public static int BandCount { get { return Mathf.Max(1, _latitudes.Length - 1); } }
        public static string Warning { get { return _warning; } }

        public static void Reload(string latitudeCsv, string perBandCsv, float equatorCells, float polarCells)
        {
            _equatorCells = equatorCells;
            _polarCells = polarCells;
            _warning = string.Empty;

            List<float> lats = ParseFloats(latitudeCsv);
            lats.RemoveAll(delegate (float v) { return v < 0f || v > 90f; });
            lats.Sort();
            if (lats.Count < 2)
            {
                _warning = "回归线纬度表无效，已改用默认表。";
                lats = new List<float>(DefaultLatitudes);
            }
            if (lats[0] > 0.001f) { lats.Insert(0, 0f); }
            if (lats[lats.Count - 1] < 89.999f) { lats.Add(90f); }
            _latitudes = lats.ToArray();

            List<float> per = ParseFloats(perBandCsv);
            if (per.Count == BandCount)
            {
                _perBand = per.ToArray();
            }
            else
            {
                if (per.Count > 0)
                {
                    _warning = "SpacingPerBand 数量(" + per.Count + ")与带数(" + BandCount + ")不一致，已改用线性插值。";
                }
                _perBand = null;
            }
        }

        private static List<float> ParseFloats(string csv)
        {
            List<float> result = new List<float>();
            if (string.IsNullOrEmpty(csv)) { return result; }
            string[] parts = csv.Split(new char[] { ',', ';', ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries);
            for (int i = 0; i < parts.Length; i++)
            {
                float v;
                if (float.TryParse(parts[i], NumberStyles.Float, CultureInfo.InvariantCulture, out v))
                {
                    result.Add(v);
                }
            }
            return result;
        }

        /// <summary>返回 |纬度| 所在的带号（0 = 赤道带）。</summary>
        public static int BandIndex(float absLatitudeDeg)
        {
            float a = Mathf.Abs(absLatitudeDeg);
            for (int i = 0; i < BandCount; i++)
            {
                if (a < _latitudes[i + 1]) { return i; }
            }
            return BandCount - 1;
        }

        /// <summary>该纬度使用的节点间距，单位：格（赤道格）。</summary>
        public static float CellsForLatitude(float absLatitudeDeg)
        {
            int i = BandIndex(absLatitudeDeg);
            if (_perBand != null && i < _perBand.Length)
            {
                return _perBand[i];
            }
            if (BandCount <= 1)
            {
                return _equatorCells;
            }
            float t = i / (float)(BandCount - 1);
            return Mathf.Lerp(_equatorCells, _polarCells, t);
        }

        public static float CellsForPosition(Vector3 planetLocalPos)
        {
            Vector3 n = planetLocalPos.normalized;
            float latDeg = Mathf.Asin(Mathf.Clamp(n.y, -1f, 1f)) * Mathf.Rad2Deg;
            return CellsForLatitude(latDeg);
        }

        public static float LatitudeOf(Vector3 planetLocalPos)
        {
            Vector3 n = planetLocalPos.normalized;
            return Mathf.Asin(Mathf.Clamp(n.y, -1f, 1f)) * Mathf.Rad2Deg;
        }

        public static string BandLabel(int index)
        {
            if (index < 0 || index + 1 >= _latitudes.Length) { return "?"; }
            return _latitudes[index].ToString("0.#") + "° ~ " + _latitudes[index + 1].ToString("0.#") + "°";
        }

        public static string TableText()
        {
            StringBuilder sb = new StringBuilder();
            for (int i = 0; i < BandCount; i++)
            {
                sb.Append(BandLabel(i));
                sb.Append("  →  ");
                sb.Append(CellsForLatitude((_latitudes[i] + _latitudes[i + 1]) * 0.5f).ToString("0.000"));
                sb.Append(" 格");
                if (i < BandCount - 1) { sb.Append('\n'); }
            }
            return sb.ToString();
        }
    }
}
