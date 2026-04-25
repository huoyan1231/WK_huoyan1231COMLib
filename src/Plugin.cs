using BepInEx;
using BepInEx.Configuration;
using BepInEx.Logging;
using HarmonyLib;
using System.Collections.Generic;

namespace WK_huoyan1231COMLib
{
    // ====================================================================
    //  WK_huoyan1231COMLib — White Knuckle 公共组件库
    //
    //  本插件提供排行榜管理功能：
    //    - 当任意外部 Mod 超出原版 Trinket 预算时，自动禁用排行榜
    //    - 局结束后自动重置，防止污染后续局
    //
    //  其他 Mod 可通过 LeaderboardManager 静态类调用相关功能。
    // ====================================================================
    [BepInPlugin(MyPluginInfo.PLUGIN_GUID, MyPluginInfo.PLUGIN_NAME, MyPluginInfo.PLUGIN_VERSION)]
    public class Plugin : BaseUnityPlugin
    {
        internal static new ManualLogSource Logger = null!;

        /// <summary>
        /// 全局开关：是否允许本库管理排行榜状态。
        /// 其他 Mod 可通过配置项覆盖此值。
        /// </summary>
        internal static ConfigEntry<bool> EnableLeaderboardManagement = null!;

        private void Awake()
        {
            Logger = base.Logger;

            EnableLeaderboardManagement = Config.Bind(
                "General",
                "EnableLeaderboardManagement",
                true,
                "When true, this library will automatically disable leaderboards when the Trinket budget is exceeded by any mod."
            );

            if (EnableLeaderboardManagement.Value)
            {
                var harmony = new Harmony(MyPluginInfo.PLUGIN_GUID);
                harmony.PatchAll();
                Logger.LogInfo($"[{MyPluginInfo.PLUGIN_NAME}] v{MyPluginInfo.PLUGIN_VERSION} loaded. Leaderboard management patches applied.");
            }
            else
            {
                Logger.LogInfo($"[{MyPluginInfo.PLUGIN_NAME}] v{MyPluginInfo.PLUGIN_VERSION} loaded but leaderboard management is disabled via config.");
            }
        }
    }

    // ====================================================================
    //  LeaderboardManager — 公共静态 API
    //
    //  供同一进程内其他 BepInEx 插件调用：
    //    LeaderboardManager.DisableForThisRun("YourMod reason");
    //    LeaderboardManager.TryRestore("YourMod reason");
    // ====================================================================
    public static class LeaderboardManager
    {
        // 记录哪些 Mod（按 GUID）请求过禁用排行榜
        private static readonly HashSet<string> _disabledBy = new HashSet<string>();

        /// <summary>
        /// 禁用排行榜，并记录请求者 GUID（或任意标识字符串）。
        /// </summary>
        public static void DisableForThisRun(string requesterId)
        {
            if (_disabledBy.Add(requesterId))
            {
                CL_Leaderboard.WK_Leaderboard_Core.disableLeaderboards = true;
                Plugin.Logger.LogInfo($"[COMLib] Leaderboards disabled by: {requesterId}");
            }
        }

        /// <summary>
        /// 撤销某个请求者的禁用请求。
        /// 只有所有请求者都撤销后，排行榜才会真正恢复。
        /// </summary>
        public static void TryRestore(string requesterId)
        {
            _disabledBy.Remove(requesterId);
            if (_disabledBy.Count == 0)
            {
                CL_Leaderboard.WK_Leaderboard_Core.disableLeaderboards = false;
                Plugin.Logger.LogInfo($"[COMLib] Leaderboards re-enabled (all requesters cleared).");
            }
            else
            {
                Plugin.Logger.LogInfo($"[COMLib] {requesterId} cleared, but leaderboards still disabled by: {string.Join(", ", _disabledBy)}");
            }
        }

        /// <summary>
        /// 局结束时强制清空所有禁用请求并恢复排行榜。
        /// 由 Patch_Finish 在每局结束时自动调用。
        /// </summary>
        public static void ResetAll()
        {
            if (_disabledBy.Count > 0)
            {
                _disabledBy.Clear();
                CL_Leaderboard.WK_Leaderboard_Core.disableLeaderboards = false;
                Plugin.Logger.LogInfo($"[COMLib] Run ended — leaderboard disable state fully reset.");
            }
        }

        /// <summary>
        /// 辅助方法：根据已选 Trinket 名称列表判断是否超出原版预算。
        /// 原版规则：Trinkets 总 cost &lt;= (Bindings 总 cost + 1)
        /// </summary>
        public static bool IsTrinketBudgetExceeded(List<string> trinketNames)
        {
            int trinketCost = 0;
            int bindingBudget = 1; // 原版基础预算为 1

            foreach (string name in trinketNames)
            {
                Trinket asset = CL_AssetManager.GetTrinketAsset(name);
                if (asset == null) continue;

                if (asset.isBinding)
                    bindingBudget += asset.cost;
                else
                    trinketCost += asset.cost;
            }

            return trinketCost > bindingBudget;
        }
    }

    // ====================================================================
    // Patch 1: M_Gamemode.StartFreshGamemode — Postfix
    //   游戏正式开始时检查是否已有 Mod 超出预算，更新排行榜状态。
    //   （此处仅处理本库自身逻辑；外部 Mod 应在自己的 StartFreshGamemode
    //    Patch 中调用 LeaderboardManager.DisableForThisRun / TryRestore）
    // ====================================================================
    [HarmonyPatch(typeof(M_Gamemode), "StartFreshGamemode")]
    internal static class Patch_StartFreshGamemode
    {
        static void Postfix()
        {
            // 本库内部不主动检测 Trinket 预算；
            // 由依赖此库的其他 Mod 负责调用 LeaderboardManager.DisableForThisRun()。
            Plugin.Logger.LogInfo("[COMLib] StartFreshGamemode called. External mods may now register leaderboard disable requests.");
        }
    }

    // ====================================================================
    // Patch 2: M_Gamemode.Finish — Postfix
    //   局结束后强制重置所有排行榜禁用请求，防止污染后续局。
    // ====================================================================
    [HarmonyPatch(typeof(M_Gamemode), "Finish")]
    internal static class Patch_Finish
    {
        static void Postfix()
        {
            LeaderboardManager.ResetAll();
        }
    }
}
