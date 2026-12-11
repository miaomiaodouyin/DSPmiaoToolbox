// ---------------------------------------------------------------------------
// FilterButtonController.cs —— 建设面板上的"筛选删除"入口按钮
// 设计（依据 b1/b6 汇总的核实）：
//   - 参照物：uxChainButton(SHIFT) / uxFacilityCheck(建设设施勾选框)。镜像它的
//     Image(sprite/type/color) 与 RectTransform 锚点/位置。
//   - 位置：uxAreaButton(F3 区域选择) 与 uxFacilityCheck 之间的空槽（游戏截图 m00001 红框）。
//     用 GetWorldCorners 世界坐标取中点，再转回 uxGroup 本地坐标。缝隙太小退到链式右侧。
//   - 显隐：仅拆除模式（menu.isDismantleMode）。
//   - 不克隆游戏按钮 GO：克隆会把序列化 onClick 持久化字符串带过来（点筛选=切链式模式）。
//     全新建 GO + 拷贝 sprite/color（失败则用纯色块兜底，不影响功能）。
//   - 交互：UGUI Button + FdHover(悬停x1.18/按下x0.82) + AttachBounce 回弹（经验文档成熟方案）。
// ---------------------------------------------------------------------------
using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.UI;

namespace DSPBlueprintOffset
{
    internal static class FilterButtonController
    {
        private static GameObject _btn;
        private static Image _icon;
        private static FdHover _hover;
        private static bool _warned;
        private static bool _placed;

        // 外观锁定状态（1.5.5）：观察→写一次→永久锁定
        private static bool _lookLocked;
        private static int _lookFrames;
        private static Sprite _pendSpr;
        private static Color _pendCol;
        private static int _pendStable;
        private static Color? _restIconCol;   // 原版静息按钮的图标子物体颜色（漏斗图标用真值色）

        private static readonly Color IdleTint = new Color(0.94f, 0.96f, 1f, 0.82f);  // 图标兜底色（仅淡入中间态 alpha 过低时临时用，锁定后换原版真值）

        internal static void Reset()
        {
            _btn = null;
            _icon = null;
            _hover = null;
            _placed = false;
            _lookLocked = false;
            _lookFrames = 0;
            _pendSpr = null;
            _pendCol = default(Color);
            _pendStable = 0;
            _restIconCol = null;
            _lastOcc = null;
            _lastOccAt = -999f;
            _f1Cached = false;
        }

        /// <summary>建设面板每帧调用（_OnUpdate / UpdateUXPanel Postfix）。</summary>
        internal static void OnBuildMenuTick(UIBuildMenu menu)
        {
            if (menu == null) return;
            try { Tick(menu); }
            catch (Exception ex) { WarnOnce("筛选按钮更新失败：" + ex); }
        }

        private static void Tick(UIBuildMenu menu)
        {
            bool dismantle = false;
            try { dismantle = menu.isDismantleMode; } catch { }
            if (!dismantle)
            {
                Hide();
                return;
            }

            if (_btn == null)
            {
                if (!Create(menu)) { Hide(); return; }
                _placed = false;
            }

            // 位置跟随（本地坐标布局，每帧重算，跟随分辨率/行布局变化）
            Place(menu);
            if (!_placed) { Hide(); return; }   // 参照尚未布局好：先不出，绝不乱放

            UguiKit.SetOn(_btn, true);

            // 世界坐标校验：按钮必须落在参照按钮附近（防止任何坐标语义错位导致乱飘）
            if (!VerifyNearRow(menu)) { Hide(); _placed = false; return; }

            // 外观锁定（1.5.5）：用户反馈「刚打开正常，渐渐变亮」——逐帧跟随原版按钮的
            // 过渡动画颜色会跟着漂移（原版 hover/选中过渡会短暂改变三按钮颜色，多数派随之变亮）。
            // 改为：创建后观察原版静息外观，稳定后写一次并永久锁定；图标不做任何增强效果。
            if (!_lookLocked) StabilizeLook(menu);
        }

        /// <summary>创建后观察原版三按钮的静息外观（多数派 sprite/颜色 + 静息按钮的图标子物体颜色），
        /// 稳定判据：同一 (sprite,颜色) 连续 20 帧、且颜色 alpha>0.5（避开面板淡入动画中间态）。
        /// 最长观察 600 帧（约 10 秒）后强制锁定，保证按钮永不变亮/漂移。锁定后不再有任何动态外观。</summary>
        private static void StabilizeLook(UIBuildMenu menu)
        {
            Sprite spr; GameObject restGo; Color col;
            if (!MajorityRootLook(menu, out spr, out col, out restGo)) { _lookFrames++; return; }

            if (_pendSpr == spr && ColorDistance(_pendCol, col) < 0.01f && col.a > 0.5f)
            {
                if (++_pendStable >= 20)
                {
                    Color iconCol;
                    if (restGo != null && TryVanillaIconColor(restGo, out iconCol)) _restIconCol = iconCol;
                    ApplyLook(spr, col);
                    return;
                }
            }
            else { _pendSpr = spr; _pendCol = col; _pendStable = 1; }

            ++_lookFrames;
            if (_lookFrames > 600)
            {
                // 超时强制锁定：仅当确实观察到过外观时才写（防 _pendCol=default 全零色把底板写成全透明黑）
                if (_pendStable > 0 && _pendCol.a > 0.05f) ApplyLook(_pendSpr, _pendCol);
                else _lookLocked = true;   // 从未观察到稳定外观：只锁死维持现状
            }
        }

        /// <summary>读取原版按钮「图标子物体」的颜色（第一个有 sprite 的非根 Image）——漏斗图标的真值色。</summary>
        private static bool TryVanillaIconColor(GameObject protoGo, out Color col)
        {
            col = default(Color);
            try
            {
                Image[] imgs = protoGo.GetComponentsInChildren<Image>(true);
                for (int i = 0; i < imgs.Length; i++)
                {
                    Image im = imgs[i];
                    if (im == null || im.transform == protoGo.transform) continue;
                    if (im.sprite == null) continue;
                    if (im.color.a < 0.3f) continue;   // 避开淡入中间态
                    col = im.color;
                    return true;
                }
            }
            catch { }
            return false;
        }

        /// <summary>一次性写入最终外观并永久锁定：面板 sprite/颜色（含 alpha 修复）、图标颜色（原版真值，
        /// 拿不到则维持现状）。此后任何帧都不再改动外观——这就是「不需要增强效果」的实现方式。</summary>
        private static void ApplyLook(Sprite spr, Color col)
        {
            _lookLocked = true;
            try
            {
                if (_btn == null) return;
                Image bg = _btn.GetComponent<Image>();
                if (bg != null && spr != null && bg.sprite != null && spr.name != bg.sprite.name)
                    bg.sprite = spr;
                if (_hover != null && ColorDistance(_hover.Base, col) > 0.01f)
                {
                    _hover.Base = col;    // 含 alpha——顺带修复克隆冻结的淡入中间态（1.0.7 老问题）
                    _hover.Refresh();
                }
                if (_icon != null && _restIconCol.HasValue && _icon.color != _restIconCol.Value)
                    _icon.color = _restIconCol.Value;
                FdPlugin.Info(string.Format("筛选按钮外观已锁定：面板={0} 颜色={1} 图标色={2}",
                    spr != null ? spr.name : "无", col, _icon != null ? _icon.color.ToString() : "-"));
            }
            catch (Exception ex) { WarnOnce("外观锁定失败：" + ex); }
        }

        private static void Hide()
        {
            if (_btn != null && _btn.activeSelf) _btn.SetActive(false);
        }

        // ------------------------------------------------------------------

        private static int _createFailFrame = -9999;

        private static bool Create(UIBuildMenu menu)
        {
            if (Time.frameCount - _createFailFrame < 60) return false;   // 失败冷却
            try
            {
                Transform parent = FindHost(menu);
                if (parent == null) { WarnOnce("找不到 uxGroup，筛选按钮未创建。"); return false; }

                // ---- 首选：克隆「静息态」原版按钮（1.5.4 亮度修复核心）----
                // 亮度根因定案：拆除模式下 F1(单选) 恒为选中态，克隆它 = 克隆「选中态外观」
                // （sprite 和颜色都是高亮变体）→ 按钮天生比 F2/F3 亮一截。八轮"亮度不对"全部源于此。
                // 修法：三个工具按钮里 (sprite,颜色) 组合出现 2/3 次的 = 静息态（选中态只有 1 个），
                // 克隆那个按钮——sprite 与颜色一起抄对，无论原版用换图还是换色机制都覆盖。
                GameObject proto = PickRestProto(menu);
                if (proto != null)
                {
                    GameObject clone = null;
                    try
                    {
                        clone = UnityEngine.Object.Instantiate(proto, parent);
                        clone.name = "FD_FilterButton";
                        clone.SetActive(false);           // 先失活再剥组件：避免 OnDisable/OnDestroy 副作用
                        StripInteractive(clone);
                        _btn = clone;
                    }
                    catch (Exception ex)
                    {
                        WarnOnce("克隆原版按钮失败，改用手工样式：" + ex.Message);
                        if (clone != null) UnityEngine.Object.Destroy(clone);
                        _btn = null;
                    }
                }

                // ---- 兜底：克隆失败则纯手工（旧路径） ----
                if (_btn == null)
                {
                    RectTransform refRt = FindRefRect(menu);
                    _btn = new GameObject("FD_FilterButton", typeof(RectTransform));
                    RectTransform rt0 = _btn.transform as RectTransform;
                    rt0.SetParent(parent, false);
                    CopyAnchors(rt0, refRt);
                    rt0.sizeDelta = refRt != null ? refRt.sizeDelta : new Vector2(40f, 44f);
                    Image bg0 = _btn.AddComponent<Image>();
                    CopyVisual(bg0, refRt);
                    _icon = CreateFunnelIcon(rt0, Mathf.Floor(rt0.rect.height * 0.55f));
                }

                RectTransform rt = _btn.transform as RectTransform;
                Image bg = _btn.GetComponent<Image>();
                if (bg == null) bg = _btn.AddComponent<Image>();
                rt.localScale = Vector3.one;          // 一次性归一；Place 不再每帧写，
                rt.localRotation = Quaternion.identity;   // 避免与 AttachBounce 回弹动画互写打架

                // ---- 可见性保障 ----
                // 1) 原版按钮视觉可能是 UIButton 运行时换 sprite（初始 null）→ 剥离后全隐形。
                //    根 Image 无 sprite 时挂自制圆角背景兜底（可见性优先）。
                if (bg.sprite == null)
                {
                    bg.sprite = UguiKit.SpriteFrom(UguiKit.GenRounded(64, 64, 9f,
                        new Color(1f, 1f, 1f, 1f), new Color(0f, 0f, 0f, 0f), 0f), new Vector4(14f, 14f, 14f, 14f));
                    bg.type = Image.Type.Sliced;
                    bg.color = new Color(0.16f, 0.20f, 0.26f, 0.88f);   // 原版未选中态深藏青
                }

                // 2) 尺寸：拉伸锚下视觉宽度=锚带宽+sizeDelta，克隆体已继承原版全部锚定/尺寸，
                //    不要手写 sizeDelta（1.1.2 教训）。只加 LayoutElement.ignoreLayout 防父布局干扰。
                LayoutElement le = _btn.GetComponent<LayoutElement>();
                if (le == null) le = _btn.AddComponent<LayoutElement>();
                le.ignoreLayout = true;
                float refH = rt.rect.height > 2f ? rt.rect.height : 54f;

                // 3) 图标/标签（尺寸用克隆体实际高度）
                ReplaceIconWithFunnel(_btn, refH);
                EnsureLabel(menu, _btn);

                // 4) 诊断 dump（一次性：克隆体组件树 + sprite + 尺寸），再有问题看日志即可定位
                DumpCloneStructure(_btn);

                Button b = _btn.GetComponent<Button>();
                if (b == null) b = _btn.AddComponent<Button>();
                b.targetGraphic = bg;
                b.transition = Selectable.Transition.None;
                b.onClick.AddListener(OnClick);

                FdHover h = _btn.GetComponent<FdHover>();
                if (h == null) h = _btn.AddComponent<FdHover>();
                h.Bg = bg;
                h.Base = bg.color;
                Color rest0;
                if (MajorityRootColor(menu, out rest0)) h.Base = rest0;   // 别冻结过渡动画的中间色（1.0.7 教训）
                h.Scale = 1f;                         // 原版按钮不做悬停缩放
                _hover = h;
                UguiKit.AttachBounce(b);

                _btn.SetActive(false);   // 第一次 Tick 再显示
                FdPlugin.Info("筛选按钮已创建（" + (proto != null ? "克隆原版样式" : "手工兜底样式") + "）。");
                return true;
            }
            catch (Exception ex)
            {
                WarnOnce("筛选按钮创建失败：" + ex);
                if (_btn != null) { UnityEngine.Object.Destroy(_btn); _btn = null; }   // 别留半成品孤儿
                _createFailFrame = Time.frameCount;   // 60帧冷却：持续失败不再每帧泄一个克隆体
                return false;
            }
        }

        /// <summary>挑「静息态」的原版工具按钮做克隆原型：三个按钮里 (sprite,颜色)
        /// 组合出现 ≥2 次的即静息态（选中态只有一个按钮）。同时一次性 dump 三按钮的
        /// sprite/颜色与图标子物体颜色（实机亮度真值，调参不再猜）。
        /// 找不到多数派时退回旧逻辑（多数派颜色按钮 / F1 本体）。</summary>
        private static GameObject PickRestProto(UIBuildMenu menu)
        {
            try
            {
                Component[] cands = new Component[] { menu.uxSingleButton, menu.uxChainButton, menu.uxAreaButton };
                GameObject[] gos = new GameObject[3];
                string[] spr = new string[3];
                Color[] col = new Color[3];
                int n = 0;
                System.Text.StringBuilder sb = new System.Text.StringBuilder();
                for (int i = 0; i < cands.Length; i++)
                {
                    if (cands[i] == null || !cands[i].gameObject.activeInHierarchy) continue;
                    Image im = cands[i].gameObject.GetComponent<Image>();
                    if (im == null || im.sprite == null) continue;
                    gos[n] = cands[i].gameObject; spr[n] = im.sprite.name; col[n] = im.color; n++;
                    sb.Append("\n  ").Append(cands[i].name)
                      .Append(" 根spr=").Append(im.sprite.name).Append(" 根col=").Append(im.color);
                    // 图标子物体颜色（第一个有 sprite 的子 Image）
                    Image[] kids = cands[i].gameObject.GetComponentsInChildren<Image>(true);
                    for (int k = 0; k < kids.Length; k++)
                    {
                        if (kids[k] == null || kids[k].transform == cands[i].transform) continue;
                        if (kids[k].sprite == null) continue;
                        sb.Append(" 图标spr=").Append(kids[k].sprite.name).Append(" col=").Append(kids[k].color);
                        break;
                    }
                }
                if (!_geoLogged)
                    FdPlugin.Info("原版三按钮外观（静息态克隆用）：" + sb.ToString());

                int best = -1, bestCnt = 0;
                for (int i = 0; i < n; i++)
                {
                    int cnt = 0;
                    for (int j = 0; j < n; j++)
                        if (spr[j] == spr[i] && ColorDistance(col[j], col[i]) < 0.02f) cnt++;
                    if (cnt > bestCnt) { bestCnt = cnt; best = i; }
                }
                if (best >= 0 && bestCnt >= 2) return gos[best];   // 静息态按钮

                // 无多数派（三按钮外观互不相同）→ 退旧逻辑
                GameObject p = PickVanillaProto(menu);
                if (p != null) return p;
                return (menu.uxSingleButton != null && menu.uxSingleButton.gameObject.activeInHierarchy)
                    ? menu.uxSingleButton.gameObject : null;
            }
            catch { return null; }
        }

        /// <summary>三工具按钮根 (sprite,颜色) 的多数派外观（2/3 相同 = 静息态），供每帧同步。
        /// 只同步颜色不够：1.5.4 实锤原版选中态还会换 sprite，亮暗由两者共同决定。</summary>
        private static bool MajorityRootLook(UIBuildMenu menu, out Sprite restSprite, out Color restColor, out GameObject restGo)
        {
            restSprite = null; restColor = default(Color); restGo = null;
            try
            {
                Component[] cands = new Component[] { menu.uxSingleButton, menu.uxChainButton, menu.uxAreaButton };
                Sprite[] sps = new Sprite[3]; Color[] cols = new Color[3]; GameObject[] gos = new GameObject[3];
                int n = 0;
                for (int i = 0; i < cands.Length; i++)
                {
                    if (cands[i] == null || !cands[i].gameObject.activeInHierarchy) continue;
                    Image im = cands[i].gameObject.GetComponent<Image>();
                    if (im == null || im.sprite == null) continue;
                    sps[n] = im.sprite; cols[n] = im.color; gos[n] = cands[i].gameObject; n++;
                }
                for (int i = 0; i < n; i++)
                {
                    int cnt = 0;
                    for (int j = 0; j < n; j++)
                        if (sps[j] == sps[i] && ColorDistance(cols[j], cols[i]) < 0.02f) cnt++;
                    if (cnt >= 2) { restSprite = sps[i]; restColor = cols[i]; restGo = gos[i]; return true; }
                }
            }
            catch { }
            return false;
        }

        private static bool MajorityRootColor(UIBuildMenu menu, out Color rest)
        {
            Sprite s; GameObject g;
            return MajorityRootLook(menu, out s, out rest, out g);
        }

        /// <summary>旧兜底：多数派「颜色」按钮（无 sprite 概念，仅当三按钮外观互不相同且无颜色多数派时用）。</summary>
        private static GameObject PickVanillaProto(UIBuildMenu menu)
        {
            try
            {
                Component[] cands = new Component[] { menu.uxSingleButton, menu.uxChainButton, menu.uxAreaButton };
                GameObject best = null; Color bestColor = default(Color); int bestCount = 0;
                for (int i = 0; i < cands.Length; i++)
                {
                    if (cands[i] == null) continue;
                    GameObject go = cands[i].gameObject;
                    if (!go.activeInHierarchy) continue;
                    Image img = go.GetComponent<Image>();
                    if (img == null || img.sprite == null) continue;
                    int cnt = 1;
                    for (int j = 0; j < cands.Length; j++)
                    {
                        if (j == i || cands[j] == null || !cands[j].gameObject.activeInHierarchy) continue;
                        Image ij = cands[j].gameObject.GetComponent<Image>();
                        if (ij != null && ColorDistance(ij.color, img.color) < 0.02f) cnt++;
                    }
                    if (cnt > bestCount) { bestCount = cnt; best = go; bestColor = img.color; }
                }
                if (best != null && bestCount >= 2)
                {
                    Image bi = best.GetComponent<Image>();
                    bi.color = bestColor;             // 多数派颜色 = 非高亮态，确保克隆下来不是橙色
                    return best;
                }
                return best;                          // 全不同色时退而求其次
            }
            catch { return null; }
        }

        private static float ColorDistance(Color a, Color b)
        {
            float dr = a.r - b.r, dg = a.g - b.g, db = a.b - b.b, da = a.a - b.a;
            return Mathf.Sqrt(dr * dr + dg * dg + db * db + da * da);
        }

        /// <summary>剥掉克隆体上的交互组件（UIButton/Button/事件器…），只保留视觉（Image/Text/Outline/Shadow）。</summary>
        private static void StripInteractive(GameObject go)
        {
            MonoBehaviour[] mbs = go.GetComponentsInChildren<MonoBehaviour>(true);
            // 先收集后删，避免边遍历边改
            List<MonoBehaviour> kill = new List<MonoBehaviour>();
            for (int i = 0; i < mbs.Length; i++)
            {
                MonoBehaviour mb = mbs[i];
                if (mb == null) continue;
                if (mb is Image || mb is Text || mb is Outline || mb is Shadow) continue;
                kill.Add(mb);
            }
            for (int i = 0; i < kill.Count; i++) UnityEngine.Object.DestroyImmediate(kill[i]);
        }

        /// <summary>把克隆体里的原版图标换成漏斗：优先找名为 icon 的子 Image，否则取最大的子 Image。</summary>
        private static void ReplaceIconWithFunnel(GameObject go, float refH)
        {
            Image root = go.GetComponent<Image>();
            Image icon = null; float bestA = -1f;
            Image[] imgs = go.GetComponentsInChildren<Image>(true);
            for (int i = 0; i < imgs.Length; i++)
            {
                Image im = imgs[i];
                if (im == null) continue;
                if (im.transform == go.transform) continue;   // 根（背景板）保留 raycast 接点击
                im.raycastTarget = false;                     // 子 Graphic 一律不接点击，防止抢走 Button 事件
                if (im.sprite == null) continue;
                string n = im.gameObject.name.ToLowerInvariant();
                if (n.Contains("icon")) { icon = im; break; }
                float a = im.rectTransform.rect.width * im.rectTransform.rect.height;
                if (a > bestA) { bestA = a; icon = im; }
            }
            Sprite funnel = SpriteGen.FunnelSprite();
            float iconSize = Mathf.Floor(refH * 0.55f);
            if (iconSize < 8f) iconSize = 24f;
            if (icon != null)
            {
                // 图标子物体：清掉其占位尺寸干扰，按参照按钮高度定尺寸
                icon.sprite = funnel;
                icon.type = Image.Type.Simple;
                icon.preserveAspect = true;
                // 保留原版子图标继承来的颜色（1.5.5：不做任何增亮）；alpha 过低=克隆冻结的淡入中间态，先给兜底色，
                // 稍后外观锁定时（ApplyLook）会用原版真值色校正。
                if (icon.color.a < 0.3f) icon.color = IdleTint;
                RectTransform irt = icon.rectTransform;
                irt.anchorMin = new Vector2(0.5f, 0.5f);
                irt.anchorMax = new Vector2(0.5f, 0.5f);
                irt.pivot = new Vector2(0.5f, 0.5f);
                irt.sizeDelta = new Vector2(iconSize, iconSize);
                irt.anchoredPosition = Vector2.zero;
                _icon = icon;
                return;
            }
            // 克隆体没有可用的图标子物体（比如全部 sprite 为 null）→ 居中自建漏斗
            _icon = CreateFunnelIcon((RectTransform)go.transform, iconSize);
        }

        /// <summary>克隆体组件树 dump（一次性诊断：名字/组件/sprite/尺寸）。</summary>
        private static void DumpCloneStructure(GameObject go)
        {
            if (_dumpLogged) return;   // 一次性：面板反复重建不再刷全树日志
            try
            {
                _dumpLogged = true;
                System.Text.StringBuilder sb = new System.Text.StringBuilder();
                Transform[] ts = go.GetComponentsInChildren<Transform>(true);
                for (int i = 0; i < ts.Length; i++)
                {
                    Transform t = ts[i];
                    sb.Append("\n  [").Append(t.name).Append("]");
                    Component[] cs = t.GetComponents<Component>();
                    for (int j = 0; j < cs.Length; j++)
                    {
                        Component c = cs[j];
                        if (c == null) { sb.Append("<已销毁>"); continue; }
                        sb.Append(c.GetType().Name);
                        Image im = c as Image;
                        if (im != null)
                        {
                            RectTransform irt = im.transform as RectTransform;
                            sb.Append("(spr=").Append(im.sprite != null ? im.sprite.name : "null")
                              .Append(" col=").Append(im.color)
                              .Append(" size=").Append(irt != null ? irt.rect.size.ToString() : "?").Append(")");
                        }
                    }
                }
                FdPlugin.Info("克隆体结构：" + sb.ToString());
            }
            catch { }
        }

        /// <summary>1.5.7：按用户要求「干脆文本删除」——按钮不放任何文字，克隆体自带的提示位文本直接隐藏。</summary>
        private static void EnsureLabel(UIBuildMenu menu, GameObject go)
        {
            try
            {
                Text[] ts = go.GetComponentsInChildren<Text>(true);   // 全部藏掉，防热键标签等多余文本残留
                for (int i = 0; i < ts.Length; i++) ts[i].gameObject.SetActive(false);
            }
            catch { }
        }

        private static void OnClick()
        {
            try { FilterWindow.ToggleOpen(); }
            catch (Exception ex) { FdPlugin.Error("打开筛选窗口失败：" + ex); }
        }

        // ---- 宿主与参照 ----

        private static Transform FindHost(UIBuildMenu menu)
        {
            if (menu.uxGroup != null) return menu.uxGroup.transform;
            return menu.transform;
        }

        private static RectTransform FindRefRect(UIBuildMenu menu)
        {
            // 链式按钮（SHIFT）作为视觉参照；退化到区域(F3)按钮
            if (menu.uxChainButton != null) return menu.uxChainButton.transform as RectTransform;
            if (menu.uxAreaButton != null) return menu.uxAreaButton.transform as RectTransform;
            if (menu.uxSingleButton != null) return menu.uxSingleButton.transform as RectTransform;
            return null;
        }

        private static void CopyAnchors(RectTransform rt, RectTransform refRt)
        {
            if (refRt == null) return;
            rt.anchorMin = refRt.anchorMin;
            rt.anchorMax = refRt.anchorMax;
            rt.anchoredPosition = refRt.anchoredPosition;
            rt.pivot = refRt.pivot;
            rt.localScale = Vector3.one;
        }

        private static void CopyVisual(Image img, RectTransform refRt)
        {
            Image src = null;
            if (refRt != null) src = refRt.GetComponent<Image>();
            if (src != null && src.sprite != null)
            {
                img.sprite = src.sprite;
                img.type = src.type;
                img.pixelsPerUnitMultiplier = src.pixelsPerUnitMultiplier;
                img.color = new Color(1f, 1f, 1f, 0.85f);
            }
            else
            {
                img.sprite = UguiKit.SpriteFrom(UguiKit.GenRounded(64, 64, 8f,
                    new Color(1f, 1f, 1f, 1f), new Color(0f, 0f, 0f, 0f), 0f),
                    new Vector4(10f, 10f, 10f, 10f));
                img.type = Image.Type.Sliced;
                img.color = new Color(0.22f, 0.26f, 0.31f, 0.9f);
            }
        }

        // ---- 位置：场景序列化真值锚定（1.5.3）----
        //
        // gh-research 从游戏 level0 场景读出的 Build Menu 真值（BPT prefab 逐字节交叉验证）：
        //   ux-group：锚(0,0)-(1,0) 全宽横条贴底，sizeDelta(0,230)，pivot(0,0)；
        //   四个 ux 按钮全为中心锚 (0.5,0.5)-(0.5,0.5)、54×54、pivot(0.5,0.5)、y=11：
        //     button-single(uxSingleButton,F1光标)=(-234,11)  button-area(uxAreaButton,F2网格)=(-182,11)
        //     button-chain(uxChainButton,SHIFT)=(-130,11)     button-level=(-78,11)（拆除模式隐藏，BlueprintTweaks 补位）
        //   格距=52；整个 Build Menu 子树（720+ 节点）零布局组件，UIBuildMenu 代码从不改 ux 子项
        //   anchoredPosition → 手动写位置绝对安全；BPT 的做法=固定 anchoredPosition 写一次。
        // 本版：anchoredPosition = F1 + (-52, 0)，即 (-286,11)——F1 左一格（用户截图红框原位），
        // 与 BPT 的 (-78,11) 槽不冲突；锚定系继承克隆体（=F1），中心锚随面板走，分辨率无关。
        // 历史翻车根因（终于定案）：此前误把 uxAreaButton 当最右的"F3 区域"以为 F1→它跨 3 格，
        // 实际它就是 F2、距 F1 仅一格 → ÷3=17.3 落进兜底常数，永远差半格。
        private const float Pitch = 52f;

        private static bool _geoLogged;
        private static string _lastOcc;
        private static bool _dumpLogged;
        private static float _lastOccAt = -999f;

        // 位置脏检查缓存（性能）：F1 的锚定系/尺寸/位置在面板布局不变时是常量
        // （UIBuildMenu 从不改 ux 子项 anchoredPosition，见上方场景真值注释），
        // 而对 RectTransform 等值重写也会脏化 rect 触发 UGUI 几何重建 →
        // 只在 F1 真值相对上次写入发生变化时才写 5 个属性。
        private static Vector2 _f1AnchorMin, _f1AnchorMax, _f1Pivot, _f1SizeDelta, _f1Pos;
        private static bool _f1Cached;

        private static void Place(UIBuildMenu menu)
        {
            RectTransform rt = _btn.transform as RectTransform;
            RectTransform f1 = SafeRt(menu.uxSingleButton);
            if (rt == null || f1 == null) { _placed = false; _f1Cached = false; return; }

            // 锚定系对齐 F1（克隆体本就继承 F1 的中心锚，这里是防御性恒等式）——脏检查后才写
            Vector2 aMin = f1.anchorMin, aMax = f1.anchorMax, piv = f1.pivot;
            Vector2 size = f1.sizeDelta;
            Vector2 pos = f1.anchoredPosition + new Vector2(-Pitch, 0f);
            if (!_f1Cached || aMin != _f1AnchorMin || aMax != _f1AnchorMax || piv != _f1Pivot
                || size != _f1SizeDelta || pos != _f1Pos)
            {
                _f1AnchorMin = aMin; _f1AnchorMax = aMax; _f1Pivot = piv;
                _f1SizeDelta = size; _f1Pos = pos;
                _f1Cached = true;
                rt.anchorMin = aMin;
                rt.anchorMax = aMax;
                rt.pivot = piv;
                rt.sizeDelta = size;
                rt.anchoredPosition = pos;
            }
            _placed = true;

            // 占用检测（纯信息，返回值未参与布局）：F1 左一格的世界中心有没有可见控件。
            // 0.5s 节流即可——此前每帧全兄弟遍历 GetWorldCorners+GetComponent 是拆除模式
            // 全程的主要每帧 UI 开销之一；占用/空闲切换日志的检测分辨率随之降为 0.5s，可接受。
            float now = Time.unscaledTime;
            if (now - _lastOccAt >= 0.5f)
            {
                _lastOccAt = now;
                Vector3 f1W = CenterWorld(f1);
                string occ;
                SlotOccupied(f1W + Vector3.left * (Pitch * f1.lossyScale.x), Pitch * f1.lossyScale.x, out occ);
                string key = occ;
                if (key != null)
                {
                    int lp = key.IndexOf('(');
                    if (lp >= 0) key = key.Substring(0, lp);   // 只比名字，忽略距离小数抖动
                }
                if (key != _lastOcc)
                {
                    _lastOcc = key;   // 占用/空闲状态切换才记一次，别每帧刷
                    if (occ != null)
                        FdPlugin.Info("槽位信息：F1 左一格有可见控件 " + occ + "（按钮原地不动）");
                }
            }

            // 首次落点：无条件打整行地图（验证实机与场景真值一致）
            if (!_geoLogged)
            {
                _geoLogged = true;
                FdPlugin.Info(string.Format(
                    "落点(首次)：写入anchored={0} | F1.an={1} F1锚={2}/{3} size={4} pivot={5}",
                    rt.anchoredPosition, f1.anchoredPosition,
                    f1.anchorMin, f1.anchorMax, f1.sizeDelta, f1.pivot));
                try
                {
                    Transform p = f1.parent;
                    if (p != null)
                    {
                        System.Text.StringBuilder sb = new System.Text.StringBuilder();
                        sb.Append("整行地图 父=").Append(p.name).Append(" 尺度=").Append(f1.lossyScale.x.ToString("F3"));
                        for (int i = 0; i < p.childCount; i++)
                        {
                            RectTransform c = p.GetChild(i) as RectTransform;
                            if (c == null) continue;
                            sb.Append("\n  [").Append(c.name).Append("]")
                              .Append(c.gameObject.activeSelf ? " 开" : " 关")
                              .Append(" an=").Append(c.anchoredPosition)
                              .Append(" 锚=").Append(c.anchorMin).Append("/").Append(c.anchorMax)
                              .Append(" size=").Append(c.sizeDelta);
                        }
                        FdPlugin.Info(sb.ToString());
                    }
                }
                catch { }
            }
        }

        private static bool SameAnchors(RectTransform a, RectTransform b)
        {
            return a != null && b != null && a.anchorMin == b.anchorMin && a.anchorMax == b.anchorMax;
        }

        /// <summary>槽位占用检测（世界坐标）：父容器下「看得见」的激活兄弟控件中心是否落在槽位附近。
        /// 只统计有可见图形的控件（根或一级子物体上有 sprite 图像 / 非空文字，alpha>0.05）——
        /// 隐形容器（CanvasGroup/纯布局节点）不占槽，杜绝误判把按钮推去面板外。</summary>
        private static bool SlotOccupied(Vector3 slotW, float pitchW, out string occupier)
        {
            occupier = null;
            Transform p = _btn.transform.parent;
            if (p == null) return false;
            float thresh = pitchW * 0.45f;
            for (int i = 0; i < p.childCount; i++)
            {
                Transform c = p.GetChild(i);
                if (c == _btn.transform) continue;
                if (!c.gameObject.activeInHierarchy) continue;
                RectTransform crt = c as RectTransform;
                if (crt == null || crt.rect.width < 10f) continue;
                if (!HasVisibleGraphic(crt)) continue;
                float d = Vector3.Distance(CenterWorld(crt), slotW);
                if (d < thresh)
                {
                    occupier = c.name + "(d=" + d.ToString("F3") + ")";
                    return true;
                }
            }
            return false;
        }

        /// <summary>控件自身或一级子物体上是否有可见图形（sprite 图像或非空文字）。</summary>
        private static bool HasVisibleGraphic(RectTransform rt)
        {
            if (VisibleSelf(rt)) return true;
            for (int i = 0; i < rt.childCount; i++)
                if (VisibleSelf(rt.GetChild(i) as RectTransform)) return true;
            return false;
        }

        private static bool VisibleSelf(RectTransform rt)
        {
            if (rt == null) return false;
            Image img = rt.GetComponent<Image>();
            if (img != null && img.sprite != null && img.color.a > 0.05f) return true;
            Text t = rt.GetComponent<Text>();
            if (t != null && !string.IsNullOrEmpty(t.text) && t.color.a > 0.05f) return true;
            return false;
        }

        private static RectTransform SafeRt(Component c)
        {
            if (c == null) return null;
            RectTransform r = c.transform as RectTransform;
            return (r != null && r.gameObject.activeInHierarchy) ? r : null;
        }

        private static readonly Vector3[] _wc = new Vector3[4];

        private static Vector3 CenterWorld(RectTransform t)
        {
            t.GetWorldCorners(_wc);
            return (_wc[0] + _wc[1] + _wc[2] + _wc[3]) * 0.25f;
        }

        /// <summary>按钮激活后的世界距离校验：离参照按钮超过 400*scale 就算放置失败。</summary>
        private static bool VerifyNearRow(UIBuildMenu menu)
        {
            try
            {
                Component probeSrc = (Component)menu.uxChainButton ?? (Component)menu.uxAreaButton ?? (Component)menu.uxSingleButton;
                if (probeSrc == null || _btn == null) return true;
                RectTransform probe = probeSrc.transform as RectTransform;
                if (probe == null || !probe.gameObject.activeInHierarchy) return true;

                float scale = 1f;
                Canvas cv = probe.GetComponentInParent<Canvas>();
                if (cv != null) scale = Mathf.Max(0.01f, cv.scaleFactor);

                Vector3 a = _btn.transform.position;
                Vector3 b = probe.transform.position;
                float d = Vector2.Distance(new Vector2(a.x, a.y), new Vector2(b.x, b.y));
                return d <= 400f * scale;
            }
            catch { return true; }   // 校验自身出错时不拦功能
        }

        // ---- 图标：程序生成漏斗（64px 4x 超采样） ----

        private static Image CreateFunnelIcon(RectTransform parent, float size)
        {
            Sprite sp = SpriteGen.FunnelSprite();
            Image img = UguiKit.NewImage(parent, "icon", 0f, 0f, size, size, sp, IdleTint,
                Image.Type.Simple, false);
            img.preserveAspect = true;
            RectTransform irt = img.transform as RectTransform;
            irt.anchorMin = new Vector2(0.5f, 0.5f);
            irt.anchorMax = new Vector2(0.5f, 0.5f);
            irt.pivot = new Vector2(0.5f, 0.5f);
            irt.anchoredPosition = Vector2.zero;
            return img;
        }

        private static void WarnOnce(string msg)
        {
            if (_warned) return;
            _warned = true;
            FdPlugin.Warn(msg);
        }
    }
}
