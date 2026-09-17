using Comfort.Common;
using EFT;
using EFT.InventoryLogic;
using EFT.UI;
using EFT.UI.Builds;
using HarmonyLib;
using Il2CppInterop.Runtime;
using Il2CppInterop.Runtime.Injection;
using Il2CppInterop.Runtime.InteropTypes;
using System;
using System.Collections.Generic;
using System.Reflection;
using TMPro;
using UnityEngine;
using UnityEngine.Events;
using UnityEngine.UI;

namespace WeaponBuildMaster
{
    // ══════════════════════════════════════════════════════════════════════
    //  5.0 移植要点（改这个文件前先读）
    //
    //  ① **三处 `is` 向下转型必须写成 TryCast<T>()**
    //     IL2CPP 下 Il2CppInterop 按【声明类型】包装对象，`is` 在代理上恒为 false。
    //     原版这三处如果照抄，功能会「加载成功但完全不工作」：
    //         currentItem is CompoundItem    → 导出会得到只有根节点的空树
    //         parentItem  is CompoundItem    → 导入会装不上任何配件
    //         newRootWeapon is Weapon        → 导入不刷新 UI
    //     而且**都不抛异常**，极难排查。（FACT.md 第 3 条，胸挂/口袋/背包那个案例）
    //
    //  ② **泛型 Unity 调用一律换非泛型重载**
    //     Instantiate<T> / GetComponent<T> / GetComponentInChildren<T> / AddComponent<T>
    //     都要求泛型实参已被 AOT 实例化，没有就是空指针级别故障（不可 catch）。
    //     Instantiate 有个坑：C# 重载决议会优先选中泛型版，必须用反射调非泛型版。
    //
    //  ③ **私有字段不用反射** —— interop 已把
    //     `_saveAsBuildButton` / `_openBuildButton` / `_profile` 生成为同名公开属性。
    //
    //  ④ **Unity 委托不是 C# 委托** —— onClick.AddListener 要经 UnityAction 转换，
    //     且必须用静态字段持久化持有，否则 GC 回收后回调变野指针。
    // ══════════════════════════════════════════════════════════════════════

    /// <summary>非泛型 Unity 组件访问。理由见文件头 ②。</summary>
    internal static class Ui
    {
        internal static T Comp<T>(Transform t) where T : Component
        {
            if (t == null) return null;
            try
            {
                var c = t.GetComponent(Il2CppType.Of<T>());
                return c == null ? null : c.TryCast<T>();
            }
            catch { return null; }
        }

        internal static T CompInChildren<T>(Transform t) where T : Component
        {
            if (t == null) return null;
            try
            {
                var c = t.GetComponentInChildren(Il2CppType.Of<T>(), true);
                return c == null ? null : c.TryCast<T>();
            }
            catch { return null; }
        }

        internal static T Add<T>(GameObject go) where T : Component
        {
            if (go == null) return null;
            try
            {
                var c = go.AddComponent(Il2CppType.Of<T>());
                return c == null ? null : c.TryCast<T>();
            }
            catch (Exception e)
            {
                Debug.LogError($"[改枪王] 挂载组件 {typeof(T).Name} 失败: {e}");
                return null;
            }
        }

        /// <summary>
        /// 复刻一个 UnityEngine.Object。
        ///
        /// ⚠ 不能写 `UnityEngine.Object.Instantiate(obj)` —— C# 重载决议会优先选中
        ///   泛型版 `Instantiate&lt;T&gt;(T)`（它更具体），而泛型版要求
        ///   `Instantiate&lt;Button&gt;` 这个实例化在 AOT 构建里存在，不保证。
        ///   所以这里显式反射取**非泛型** `Instantiate(Object)`。
        /// </summary>
        private static MethodInfo _instantiate;

        internal static UnityEngine.Object Clone(UnityEngine.Object original)
        {
            if (original == null) return null;
            try
            {
                if (_instantiate == null)
                {
                    _instantiate = AccessTools.Method(typeof(UnityEngine.Object), "Instantiate",
                        new[] { typeof(UnityEngine.Object) });
                    if (_instantiate == null)
                    {
                        throw new MissingMethodException("UnityEngine.Object.Instantiate(Object) 未找到");
                    }
                }
                return _instantiate.Invoke(null, new object[] { original }) as UnityEngine.Object;
            }
            catch (Exception e)
            {
                Debug.LogError($"[改枪王] 克隆按钮失败: {e}");
                return null;
            }
        }
    }

    /// <summary>
    /// 自定义的按钮状态更新器（支持设置目标文本以防止被游戏底层改名）。
    ///
    /// ⚠ IL2CPP 强制要求 `(IntPtr ptr) : base(ptr)` 构造函数；
    ///   且类型必须先经 ClassInjector 注册进 il2cpp 域才能 AddComponent。
    /// </summary>
    public class SparkButtonUpdater : MonoBehaviour
    {
        public SparkButtonUpdater(IntPtr ptr) : base(ptr) { }

        public EditBuildScreen ScreenInstance;
        public string TargetText;

        private Button _button;
        private CanvasGroup _canvasGroup;
        private TextMeshProUGUI _buttonText;

        private void Awake()
        {
            _button = Ui.Comp<Button>(transform);
            _canvasGroup = Ui.Comp<CanvasGroup>(transform);
            _buttonText = Ui.CompInChildren<TextMeshProUGUI>(transform);
        }

        private void Update()
        {
            if (ScreenInstance == null) return;

            //更新文本
            if (_buttonText != null && !string.IsNullOrEmpty(TargetText))
            {
                var want = LocaleManager.Get(TargetText);
                if (_buttonText.text != want) _buttonText.text = want;
            }

            //按钮常亮
            if (_button != null) _button.interactable = true;
            if (_canvasGroup != null)
            {
                _canvasGroup.blocksRaycasts = true;
                _canvasGroup.alpha = 1f;
                _canvasGroup.interactable = true;
            }
        }
    }

    //自定义武器树结构
    public class RawWeaponNode
    {
        public string id;       //唯一ID
        public string tpl;      //物品ID
        public string parent;   //父节点ID
        public string slotId;   //slotId
        public int slotIndex;   //slot索引
    }

    [HarmonyPatch]
    public class EditBuildScreenShowPatch
    {
        // 持有 onClick 的托管委托，防止被 GC 回收后回调变野指针（文件头 ④）
        private static UnityAction _exportAction;
        private static UnityAction _importAction;

        /// <summary>
        /// 按名字+参数个数枚举，不写死参数类型 ——
        /// 5.0 里 Show 有两个重载，且 IEftSession 所在的命名空间也可能变。
        /// </summary>
        private static MethodBase TargetMethod()
        {
            var found = new List<MethodBase>();

            foreach (var m in AccessTools.GetDeclaredMethods(typeof(EditBuildScreen)))
            {
                if (m.Name == "Show" && m.GetParameters().Length == 4) found.Add(m);
            }

            if (found.Count == 0)
            {
                // 不能返回 null —— 那会让 PatchAll 静默通过、功能整个失效
                throw new MissingMethodException(
                    "EditBuildScreen.Show(4 参数) 未找到，改枪界面注入无法工作");
            }

            Debug.Log($"[改枪王] EditBuildScreen.Show 找到 {found.Count} 个 4 参数重载，取第一个");
            return found[0];
        }

        [HarmonyPostfix]
        public static void Postfix(EditBuildScreen __instance)
        {
            try
            {
                Inject(__instance);
            }
            catch (Exception ex)
            {
                Debug.LogError($"[改枪王] 注入按钮失败: {ex}");
            }
        }

        private static void Inject(EditBuildScreen screen)
        {
            // onClick 回调是静态方法，从这里留存当前屏幕实例
            _screen = screen;

            // ★ 直接读 interop 生成的公开属性，不再反射读私有字段（文件头 ③）
            Button originalButtonSave = screen._saveAsBuildButton;
            Button originalButtonOpen = screen._openBuildButton;

            //防御
            if (originalButtonSave == null || originalButtonOpen == null)
            {
                Debug.LogWarning("[改枪王] 找不到原版按钮（_saveAsBuildButton / _openBuildButton），跳过注入");
                return;
            }

            Transform parent = originalButtonSave.transform.parent;
            if (parent == null)
            {
                Debug.LogWarning("[改枪王] 原版按钮没有父节点，跳过注入");
                return;
            }

            //检查按钮是不是已经存在
            Transform existingExport = parent.Find("SparkExportButton");
            Transform existingImport = parent.Find("SparkImportButton");
            if (existingExport != null && existingImport != null)
            {
                existingExport.gameObject.SetActive(true);
                existingImport.gameObject.SetActive(true);
                return;
            }

            // ── 导出按钮 ──────────────────────────────────────────────
            var exportClone = Ui.Clone(originalButtonSave);
            Button exportButton = exportClone == null ? null : exportClone.TryCast<Button>();
            if (exportButton == null)
            {
                Debug.LogError("[改枪王] 导出按钮克隆失败");
                return;
            }

            exportButton.name = "SparkExportButton";
            exportButton.transform.SetParent(parent, false);
            exportButton.gameObject.SetActive(true);

            RectTransform expRect = Ui.Comp<RectTransform>(exportButton.transform);
            if (expRect != null) expRect.anchoredPosition3D += new Vector3(-150f, 0f, 0f);

            //清除事件
            exportButton.onClick.RemoveAllListeners();
            //添加自定义事件
            // ⚠ UnityAction 是 Il2CppSystem.MulticastDelegate，**不是** C# 原生委托，
            //   没有接方法组的构造函数；但它带 op_Implicit(System.Action)，
            //   所以先转成 Action 再赋给 UnityAction。
            Action exportHandler = OnExportClicked;
            _exportAction = exportHandler;          // 隐式转换
            exportButton.onClick.AddListener(_exportAction);

            // ★ 类型必须先注册进 il2cpp 域
            try { ClassInjector.RegisterTypeInIl2Cpp(typeof(SparkButtonUpdater)); }
            catch { /* 重复注册会抛，可忽略 */ }

            var expUpdater = Ui.Add<SparkButtonUpdater>(exportButton.gameObject);
            if (expUpdater != null)
            {
                expUpdater.ScreenInstance = screen;
                expUpdater.TargetText = "wbm_export_button";
            }
            if (Ui.Comp<CanvasGroup>(exportButton.transform) == null)
            {
                Ui.Add<CanvasGroup>(exportButton.gameObject);
            }

            // ── 导入按钮 ──────────────────────────────────────────────
            var importClone = Ui.Clone(originalButtonOpen);
            Button importButton = importClone == null ? null : importClone.TryCast<Button>();
            if (importButton == null)
            {
                Debug.LogError("[改枪王] 导入按钮克隆失败");
                return;
            }

            importButton.name = "SparkImportButton";
            importButton.transform.SetParent(parent, false);
            importButton.gameObject.SetActive(true);

            RectTransform impRect = Ui.Comp<RectTransform>(importButton.transform);
            if (impRect != null) impRect.anchoredPosition3D += new Vector3(-300f, 0f, 0f);

            importButton.onClick.RemoveAllListeners();
            Action importHandler = OnImportClicked;
            _importAction = importHandler;          // 同上，经 op_Implicit 转换
            importButton.onClick.AddListener(_importAction);

            var impUpdater = Ui.Add<SparkButtonUpdater>(importButton.gameObject);
            if (impUpdater != null)
            {
                impUpdater.ScreenInstance = screen;
                impUpdater.TargetText = "wbm_import_button";
            }
            if (Ui.Comp<CanvasGroup>(importButton.transform) == null)
            {
                Ui.Add<CanvasGroup>(importButton.gameObject);
            }

            Debug.Log("[改枪王] 导出 / 导入按钮已注入");
        }

        // ── 当前工作台上的武器 ────────────────────────────────────────
        //
        // `Item` 这个成员在 interop 里可能生成成属性、也可能是字段，
        // 先属性后字段各试一次，避免编译期绑死某一种。
        private static Item GetCurrentItem(EditBuildScreen screen)
        {
            try
            {
                var p = AccessTools.Property(typeof(EditBuildScreen), "Item");
                if (p != null && p.CanRead)
                {
                    var v = p.GetValue(screen) as Il2CppObjectBase;
                    if (v != null) return v.TryCast<Item>();
                }

                var f = AccessTools.Field(typeof(EditBuildScreen), "Item");
                if (f != null)
                {
                    var v = f.GetValue(screen) as Il2CppObjectBase;
                    if (v != null) return v.TryCast<Item>();
                }

                Debug.LogWarning("[改枪王] 读不到 EditBuildScreen.Item，请核对游戏版本");
            }
            catch (Exception e)
            {
                Debug.LogError($"[改枪王] 读取当前武器失败: {e}");
            }
            return null;
        }

        // 当前屏幕实例（onClick 回调是静态的，需要从这里拿）
        private static EditBuildScreen _screen;

        // ── 导出 ──────────────────────────────────────────────────────
        private static void OnExportClicked()
        {
            try
            {
                var screen = _screen;
                if (screen == null)
                {
                    Debug.LogWarning("[改枪王] 屏幕实例已失效，请重新打开改枪界面");
                    return;
                }

                Item currentWeapon = GetCurrentItem(screen);
                if (currentWeapon == null)
                {
                    Debug.Log("[改枪王] 当前工作台上没有有效的武器！");
                    PresetCodeUtils.ShowErrorMessage(LocaleManager.Get("wbm_import_warn_103"));
                    return;
                }

                //递归提取数据生成自定义武器树结构
                List<RawWeaponNode> rawTree = new List<RawWeaponNode>();
                TraverseRawTree(currentWeapon, "", "", 0, rawTree);

                Debug.Log($"[改枪王] 导出：共 {rawTree.Count} 个节点");

                //改枪码数据段计算
                string base64Data = PresetCodeUtils.EncodeSparkCode(rawTree);
                //武器名字
                string weaponName = currentWeapon.Name.Localized();
                //玩家名字
                var profile = screen._profile;
                string playerName = profile?.Nickname ?? LocaleManager.Get("wbm_default_player_name");
                //组合改枪码
                string weaponCode = $"SPT-ProjectSpark-WBM-{base64Data}\n" +
                                    $"{string.Format(LocaleManager.Get("wbm_shared_code_text"), playerName)}: {weaponName}";
                //写入剪贴板
                GUIUtility.systemCopyBuffer = weaponCode;

                Debug.Log("[改枪王] 改枪码导出成功，已复制到剪贴板");
                PresetCodeUtils.ShowMessage(LocaleManager.Get("wbm_export_successful"));
            }
            catch (Exception ex)
            {
                Debug.LogError($"[改枪王] 导出过程异常: {ex}");
                PresetCodeUtils.ShowErrorMessage(LocaleManager.Get("wbm_import_error_999"));
            }
        }

        /// <summary>
        /// 递归遍历物品树，产出扁平的 RawWeaponNode 列表。
        ///
        /// ★ `currentItem is CompoundItem` → TryCast&lt;CompoundItem&gt;()
        ///   这是本次移植最要紧的一处 —— 见文件头 ①
        /// </summary>
        private static void TraverseRawTree(Item currentItem, string parentId, string slotId,
                                            int slotIndex, List<RawWeaponNode> rawTree)
        {
            rawTree.Add(new RawWeaponNode
            {
                id = currentItem.Id,
                tpl = currentItem.TemplateId,
                parent = parentId,
                slotId = slotId,
                slotIndex = slotIndex
            });

            // ⚠ 不能写 `currentItem is CompoundItem` —— 代理对象上 is 恒 false
            var compoundItem = currentItem.TryCast<CompoundItem>();
            if (compoundItem == null) return;

            var slots = compoundItem.Slots;
            if (slots == null) return;

            for (int i = 0; i < slots.Length; i++)
            {
                Slot slot = slots[i];
                if (slot == null) continue;

                var contained = slot.ContainedItem;
                if (contained != null)
                {
                    TraverseRawTree(contained, currentItem.Id, slot.ID, i + 1, rawTree);
                }
            }
        }

        // ── 导入 ──────────────────────────────────────────────────────
        private static void OnImportClicked()
        {
            try
            {
                var screen = _screen;
                if (screen == null)
                {
                    Debug.LogWarning("[改枪王] 屏幕实例已失效，请重新打开改枪界面");
                    return;
                }

                Debug.Log("[改枪王] 尝试导入数据");

                //读取剪贴板
                string clipboardText = GUIUtility.systemCopyBuffer;
                if (string.IsNullOrWhiteSpace(clipboardText))
                {
                    Debug.Log("[改枪王] 剪贴板为空！");
                    PresetCodeUtils.ShowErrorMessage(LocaleManager.Get("wbm_import_warn_101"));
                    return;
                }

                //反序列化
                List<RawWeaponNode> importedTree;
                try
                {
                    importedTree = PresetCodeUtils.DecodeSparkCode(clipboardText);
                }
                catch (Exception ex)
                {
                    Debug.LogError($"[改枪王] 反序列化失败，剪贴板内容不是有效的改枪码: {ex.Message}");
                    PresetCodeUtils.ShowErrorMessage(LocaleManager.Get("wbm_import_warn_102"));
                    return;
                }

                if (importedTree == null || importedTree.Count == 0)
                {
                    Debug.Log("[改枪王] 导入的预设数据为空！");
                    PresetCodeUtils.ShowErrorMessage(LocaleManager.Get("wbm_import_error_201"));
                    return;
                }

                //检查当前武器
                Item currentWeapon = GetCurrentItem(screen);
                if (currentWeapon == null)
                {
                    Debug.Log("[改枪王] 当前工作台上没有武器，无法作为基底导入！");
                    PresetCodeUtils.ShowErrorMessage(LocaleManager.Get("wbm_import_warn_103"));
                    return;
                }

                //校验基底
                string weaponTemplate = importedTree[0].tpl;
                if (weaponTemplate != currentWeapon.TemplateId)
                {
                    Debug.Log($"[改枪王] 基底不匹配！当前 {currentWeapon.TemplateId}，预设 {weaponTemplate}");
                    PresetCodeUtils.ShowErrorMessage(string.Format(
                        LocaleManager.Get("wbm_error_warn_202"), ($"{weaponTemplate} Name").Localized()));
                    return;
                }

                Debug.Log("[改枪王] 前置校验全部通过，准备构造...");

                //物品构造器实例, 单例
                ItemFactory itemFactory = Singleton<ItemFactory>.Instance;
                if (itemFactory == null)
                {
                    Debug.LogError("[改枪王] ItemFactory 单例不可用");
                    PresetCodeUtils.ShowErrorMessage(LocaleManager.Get("wbm_import_error_999"));
                    return;
                }

                //存储节点
                Dictionary<string, Item> memoryItems = new Dictionary<string, Item>();
                Item newRootWeapon = null;
                //缺失的物品
                List<string> missingItemsTpl = new List<string>();

                //遍历武器树, 生成节点
                foreach (var node in importedTree)
                {
                    string freshId = Guid.NewGuid().ToString("N").Substring(0, 24);
                    Item newItem = null;
                    try
                    {
                        // ⚠ 5.0 签名：CreateItem(string id, string tpl, UnparsedData upd)
                        //   第一个参数从 MongoID 变成了 string（freshId 本来就是字符串）；
                        //   第三个参数经反汇编确认走 Il2CppObjectBaseToPtr（null 安全），
                        //   所以仍然可以传 null。
                        newItem = itemFactory.CreateItem(freshId, node.tpl, null);
                    }
                    catch (Exception ce)
                    {
                        Debug.LogWarning($"[改枪王] 构造物品 {node.tpl} 抛异常: {ce.Message}");
                        newItem = null;
                    }

                    if (newItem != null)
                    {
                        memoryItems[node.id] = newItem;
                        if (string.IsNullOrEmpty(node.parent)) newRootWeapon = newItem;
                    }
                    else
                    {
                        missingItemsTpl.Add(node.tpl);
                        Debug.LogWarning($"[改枪王] 构建失败, 无法在当前客户端找到物品 TPL: {node.tpl}" +
                                         "（可能是第三方 Mod 物品或已被删除）");
                        PresetCodeUtils.ShowErrorMessage(string.Format(
                            LocaleManager.Get("wbm_error_warn_300"), node.tpl));
                    }
                }

                //中断导入
                if (missingItemsTpl.Count > 0)
                {
                    Debug.LogError($"[改枪王] 致命错误! 发现 {missingItemsTpl.Count} 个缺失物品，导入已终止。");
                    PresetCodeUtils.ShowErrorMessage(string.Format(
                        LocaleManager.Get("wbm_error_warn_301"), missingItemsTpl.Count));
                    return;
                }

                //组合预设
                foreach (var node in importedTree)
                {
                    if (string.IsNullOrEmpty(node.parent) || node.slotIndex == 0) continue;

                    Item childItem;
                    if (!memoryItems.TryGetValue(node.id, out childItem) || childItem == null) continue;

                    Item parentItem;
                    if (!memoryItems.TryGetValue(node.parent, out parentItem) || parentItem == null) continue;

                    // ⚠ `parentItem is CompoundItem` → TryCast
                    var compoundParent = parentItem.TryCast<CompoundItem>();
                    if (compoundParent == null) continue;

                    int actualSlotIndex = node.slotIndex - 1;
                    var parentSlots = compoundParent.Slots;

                    if (parentSlots != null && actualSlotIndex >= 0 && actualSlotIndex < parentSlots.Length)
                    {
                        Slot targetSlot = parentSlots[actualSlotIndex];
                        if (targetSlot == null) continue;

                        var addResult = targetSlot.AddWithoutRestrictions(childItem);
                        if (addResult != null && addResult.Failed)
                        {
                            Debug.LogWarning($"[改枪王] 强制安装 {childItem.Name.Localized()} 到槽位 " +
                                             $"{actualSlotIndex} 失败: {addResult.Error}");
                            PresetCodeUtils.ShowErrorMessage(string.Format(
                                LocaleManager.Get("wbm_error_warn_401"),
                                childItem.Name.Localized(), actualSlotIndex));
                        }
                    }
                    else
                    {
                        Debug.LogWarning($"[改枪王] 物品 {parentItem.Name.Localized()} 没有第 {actualSlotIndex} 个槽位！");
                        PresetCodeUtils.ShowErrorMessage(string.Format(
                            LocaleManager.Get("wbm_error_warn_402"),
                            childItem.Name.Localized(), actualSlotIndex));
                    }
                }

                //更新物品预览
                // ⚠ `newRootWeapon is Weapon` → TryCast
                var finalWeapon = newRootWeapon == null ? null : newRootWeapon.TryCast<Weapon>();
                if (finalWeapon == null)
                {
                    Debug.LogError("[改枪王] 根节点不是 Weapon，无法刷新预览");
                    PresetCodeUtils.ShowErrorMessage(LocaleManager.Get("wbm_import_error_999"));
                    return;
                }

                Debug.Log("[改枪王] 树结构拼装完毕，正在推送到游戏 UI...");
                string presetName = "⭐改枪码导入预设";
                WeaponBuild fakeBuild = new WeaponBuild(
                    new MongoID(Guid.NewGuid().ToString("N").Substring(0, 24)),
                    presetName, presetName, finalWeapon, false);

                //反射调用方法, 更新显示
                MethodInfo openBuild = null;
                foreach (var m in AccessTools.GetDeclaredMethods(typeof(EditBuildScreen)))
                {
                    if (m.Name == "OpenBuild" && m.GetParameters().Length == 1) { openBuild = m; break; }
                }

                if (openBuild != null)
                {
                    openBuild.Invoke(screen, new object[] { fakeBuild });
                    Debug.Log("[改枪王] 导入成功！");
                    PresetCodeUtils.ShowMessage(LocaleManager.Get("wbm_import_successful"));
                }
                else
                {
                    Debug.LogError("[改枪王] 找不到刷新 UI 的 OpenBuild！");
                    PresetCodeUtils.ShowErrorMessage(LocaleManager.Get("wbm_error_warn_500"));
                }
            }
            catch (Exception ex)
            {
                Debug.LogError($"[改枪王] 导入发生预料之外的错误: {ex}");
                PresetCodeUtils.ShowErrorMessage(LocaleManager.Get("wbm_import_error_999"));
            }
        }
    }
}
