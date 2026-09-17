using BepInEx;
using BepInEx.Unity.IL2CPP;
using EFTBallisticCalculator;
using HarmonyLib;
using System;
using System.IO;
using System.Reflection;

namespace WeaponBuildMaster
{
    /// <summary>
    /// 塔科夫改枪王 —— SPT 5.0 (BepInEx 6 / Unity IL2CPP) 移植版。
    ///
    /// ══════════════ 与原版（4.x / Mono）的差异 ══════════════
    ///
    ///   1. `BaseUnityPlugin` → `BasePlugin`，入口 `Awake()` → `Load()`
    ///      （BepInEx 6 的 BasePlugin **不是** MonoBehaviour，没有 Awake/Start）
    ///   2. `Logger.LogInfo` → `Log.LogInfo`
    ///   3. `new XxxPatch().Enable()`（SPT.Reflection.Patching 的 ModulePatch）
    ///      → 原生 HarmonyX 的 `harmony.PatchAll(typeof(...))`
    /// </summary>
    [BepInPlugin(PluginsInfo.GUID, PluginsInfo.NAME, PluginsInfo.VERSION)]
    [BepInProcess("EscapeFromTarkov.exe")]
    public class PluginsCore : BasePlugin
    {
        //dll目录
        public static string dllPath = Assembly.GetExecutingAssembly().Location;
        public static string pluginDir = Path.GetDirectoryName(dllPath);

        public override void Load()
        {
            Log.LogInfo("塔科夫改枪王 (5.0 移植版) 正在加载...");

            // 加载配置 / 本地化
            // ⚠ 放在补丁之前：按钮文案要靠它，早初始化不会踩到空引用
            try
            {
                LocaleManager.Init(Config);
                Log.LogInfo($"[改枪王] 本地化已加载，当前语言 = {LocaleManager.CurrentLanguage?.Value}");
            }
            catch (Exception ex)
            {
                Log.LogError($"[改枪王] 本地化初始化失败: {ex}");
            }

            // 加载 Patch
            try
            {
                new Harmony(PluginsInfo.GUID).PatchAll(typeof(EditBuildScreenShowPatch));
                Log.LogInfo("[改枪王] 界面注入补丁挂载成功");
            }
            catch (Exception ex)
            {
                // 挂不上必须吵出来 —— TargetMethod() 返回 null 会让 PatchAll 静默通过
                Log.LogError($"[改枪王] 补丁挂载失败，功能将不可用: {ex}");
            }

            Log.LogInfo("[改枪王] 加载完成");
        }
    }
}
