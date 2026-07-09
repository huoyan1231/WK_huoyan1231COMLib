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
//  本插件提供两类共享功能：
//  1) 排行榜管理：
//       - 当任意外部 Mod 超出原版 Trinket 预算时，自动禁用排行榜
//       - 局结束后自动重置，防止污染后续局
//       - 其他 Mod 可通过 LeaderboardManager 静态类调用
//  2) Steam 成就管理（本库新增）：
//       - 拦截游戏向 Steam 上传成就的唯一入口
//         (CL_AchievementManager.GameAchievement.GetSteamAchievement)
//       - 多 Mod 可协调请求「禁用 Steam 成就上传」，保留游戏内进度
//         但不污染真实 Steam 成就
//       - 其他 Mod 可通过 AchievementManager 静态类调用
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

        /// <summary>
        /// 全局开关：是否允许本库拦截 Steam 成就上传。
        /// 其他 Mod 可通过 AchievementManager 静态类请求禁用成就上传。
        /// </summary>
        internal static ConfigEntry<bool> EnableAchievementManagement = null!;

        private void Awake()
        {
            Logger = base.Logger;

            EnableLeaderboardManagement = Config.Bind(
                "General",
                "EnableLeaderboardManagement",
                true,
                "When true, this library will automatically disable leaderboards when the Trinket budget is exceeded by any mod."
            );

            EnableAchievementManagement = Config.Bind(
                "General",
                "EnableAchievementManagement",
                true,
                "When true, this library will intercept Steam achievement unlocks so other mods can request disabling them."
            );

            // 任一功能启用即应用 Harmony 补丁（各项功能在补丁内自行判断是否生效）。
            if (EnableLeaderboardManagement.Value || EnableAchievementManagement.Value)
            {
                var harmony = new Harmony(MyPluginInfo.PLUGIN_GUID);
                harmony.PatchAll();
                Logger.LogInfo(
                    $"[{MyPluginInfo.PLUGIN_NAME}] v{MyPluginInfo.PLUGIN_VERSION} loaded. " +
                    $"Patches applied (leaderboard={EnableLeaderboardManagement.Value}, achievements={EnableAchievementManagement.Value})."
                );
            }
            else
            {
                Logger.LogInfo($"[{MyPluginInfo.PLUGIN_NAME}] v{MyPluginInfo.PLUGIN_VERSION} loaded but all management patches are disabled via config.");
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
    //  AchievementManager — 公共静态 API（Steam 成就管理）
    //
    //  供同一进程内其他 BepInEx 插件调用，用于禁用 Steam 成就上传：
    //    AchievementManager.DisableForThisRun("your.mod.guid");   // 本局禁用
    //    AchievementManager.TryRestore("your.mod.guid");         // 撤销本局请求
    //    AchievementManager.SetSteamAchievementsDisabled(true);   // 全局硬开关
    //    bool blocked = AchievementManager.IsSteamAchievementsDisabled();
    //
    //  原理：通过 Harmony 拦截 CL_AchievementManager.GameAchievement
    //  .GetSteamAchievement() —— 这是游戏向 Steam 上传成就的唯一入口
    //  （其内部调用 new Achievement(id).Trigger(true)）。
    //  禁用时跳过原始方法，从而不污染真实 Steam 成就，但保留游戏内
    //  flagged 进度与经验值（不影响正常游玩与解锁动画逻辑）。
    // ====================================================================
    public static class AchievementManager
    {
        // 记录哪些 Mod（按 GUID / 任意标识字符串）请求过禁用本局 Steam 成就
        private static readonly HashSet<string> _disabledBy = new HashSet<string>();

        // 全局硬开关：不受多 Mod 协调影响，也不会被 ResetAll 清除
        private static bool _globalOverride = false;

        /// <summary>
        /// 请求禁用「本局」的 Steam 成就上传，并记录请求者标识。
        /// 多个 Mod 可独立请求；只要还有一个请求者未撤销，成就上传即被禁用。
        /// </summary>
        public static void DisableForThisRun(string requesterId)
        {
            if (_disabledBy.Add(requesterId))
            {
                Plugin.Logger.LogInfo($"[COMLib] Steam achievements disabled this run by: {requesterId}");
            }
        }

        /// <summary>
        /// 撤销某请求者的「本局」禁用请求。
        /// 所有请求者都撤销后，Steam 成就上传才会恢复。
        /// </summary>
        public static void TryRestore(string requesterId)
        {
            _disabledBy.Remove(requesterId);
            if (_disabledBy.Count == 0)
            {
                Plugin.Logger.LogInfo($"[COMLib] All per-run achievement-disable requests cleared; Steam achievements re-enabled.");
            }
            else
            {
                Plugin.Logger.LogInfo($"[COMLib] {requesterId} cleared, but Steam achievements still disabled by: {string.Join(", ", _disabledBy)}");
            }
        }

        /// <summary>
        /// 全局硬开关：直接启用/禁用 Steam 成就上传。
        /// 不受多 Mod 协调影响，也不会被 ResetAll 清除。
        /// </summary>
        public static void SetSteamAchievementsDisabled(bool disabled)
        {
            _globalOverride = disabled;
            Plugin.Logger.LogInfo($"[COMLib] Steam achievements global override set to: {disabled}");
        }

        /// <summary>
        /// 查询当前是否应禁用 Steam 成就上传。供 Harmony Patch 内部调用。
        /// </summary>
        public static bool IsSteamAchievementsDisabled()
        {
            return _globalOverride || _disabledBy.Count > 0;
        }

        /// <summary>
        /// 局结束时清空所有「按局」禁用请求（全局硬开关不受影响）。
        /// 由 Patch_Finish 在每局结束时自动调用。
        /// </summary>
        public static void ResetAll()
        {
            if (_disabledBy.Count > 0)
            {
                _disabledBy.Clear();
                Plugin.Logger.LogInfo($"[COMLib] Run ended — per-run achievement-disable requests cleared.");
            }
        }
    }

    // ====================================================================
    // Patch 3: CL_AchievementManager.GameAchievement.GetSteamAchievement — Prefix
    //   游戏向 Steam 上传成就的唯一入口。当 AchievementManager 处于禁用
    //   状态时，跳过原始方法（不调用 achievement.Trigger），从而阻止
    //   成就上传到真实 Steam 账户；游戏内 flagged 进度与经验值不受影响。
    // ====================================================================
    [HarmonyPatch(typeof(CL_AchievementManager.GameAchievement), "GetSteamAchievement")]
    internal static class Patch_GetSteamAchievement
    {
        static bool Prefix(CL_AchievementManager.GameAchievement __instance)
        {
            if (AchievementManager.IsSteamAchievementsDisabled())
            {
                Plugin.Logger.LogInfo($"[COMLib] Blocked Steam achievement upload: {__instance.steamAchievementID}");
                return false; // 跳过原始方法 -> 不会调用 achievement.Trigger(true)
            }
            return true;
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
            AchievementManager.ResetAll();
        }
    }
}
