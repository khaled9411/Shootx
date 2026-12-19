#if UNITY_EDITOR
using System;
using UnityEditor;
using UnityEngine;

public static class AdSystemEditorTools
{
    [MenuItem("Shoot-X/Ads/Select or Create AdSystemConfig")]
    public static void SelectOrCreateConfig()
    {
        var config = Resources.Load<AdSystemConfig>(AdSystemConfig.ResourcePath);
        if (config == null)
        {
            const string folder = "Assets/Resources";
            if (!AssetDatabase.IsValidFolder(folder))
            {
                AssetDatabase.CreateFolder("Assets", "Resources");
            }

            config = ScriptableObject.CreateInstance<AdSystemConfig>();
            AssetDatabase.CreateAsset(config, $"{folder}/{AdSystemConfig.ResourcePath}.asset");
            AssetDatabase.SaveAssets();
            AssetDatabase.Refresh();
            Debug.Log("[AdSystemEditor] Created Assets/Resources/AdSystemConfig.asset with default safe settings.");
        }

        Selection.activeObject = config;
        EditorGUIUtility.PingObject(config);
    }

    [MenuItem("Shoot-X/Ads/Validate Ad Configuration")]
    public static void ValidateConfiguration()
    {
        var config = Resources.Load<AdSystemConfig>(AdSystemConfig.ResourcePath);
        if (config == null)
        {
            Debug.LogError("[AdSystemValidator] Assets/Resources/AdSystemConfig.asset is missing! Use Shoot-X/Ads/Select or Create AdSystemConfig.");
            return;
        }

        var warnings = config.GetValidationWarnings();
        if (warnings.Count == 0)
        {
            Debug.Log("<color=#00ff66><b>[AdSystemValidator] All ad configuration checks passed with 0 warnings!</b></color>");
        }
        else
        {
            foreach (string w in warnings)
            {
                Debug.LogWarning($"[AdSystemValidator] {w}");
            }
            Debug.Log($"[AdSystemValidator] Completed with {warnings.Count} warning(s). Review above before store submission.");
        }
    }

    [MenuItem("Shoot-X/Ads/Run Ad Policy Logic Tests")]
    public static void RunAdPolicyLogicTests()
    {
        var cfg = ScriptableObject.CreateInstance<AdSystemConfig>();
        int passed = 0;
        int failed = 0;

        void Assert(bool condition, string name)
        {
            if (condition)
            {
                passed++;
                Debug.Log($"[AdPolicyTest] PASS: {name}");
            }
            else
            {
                failed++;
                Debug.LogError($"[AdPolicyTest] FAIL: {name}");
            }
        }

        InterstitialEligibilityInput BaseEligible() => new InterstitialEligibilityInput
        {
            AdsRemoved = false,
            IsGameplayActive = false,
            IsMultiplayerContext = false,
            IsAnyFullScreenAdShowing = false,
            IsAdLoadedAndReady = true,
            IsOnline = true,
            BreakType = InterstitialBreakType.LevelComplete,
            SessionElapsedSeconds = 200f,
            HasShownInterstitialThisSession = false,
            SecondsSinceLastInterstitial = 999f,
            HasClosedRewardedAdThisSession = false,
            SecondsSinceLastRewardedAd = 999f,
            LevelsCompletedSinceLastInterstitial = 3,
            InterstitialsShownThisSession = 0
        };

        string reason;

        // 1. Eligible happy path
        Assert(AdFrequencyPolicy.CanShowInterstitial(cfg, BaseEligible(), out reason),
            "Eligible after 3 levels and 200s");

        // 2. Grace period < 180s
        var t2 = BaseEligible();
        t2.SessionElapsedSeconds = 120f;
        Assert(!AdFrequencyPolicy.CanShowInterstitial(cfg, t2, out reason),
            "Blocked during first 3 minutes (120s < 180s)");

        // 3. Levels < 3
        var t3 = BaseEligible();
        t3.LevelsCompletedSinceLastInterstitial = 2;
        Assert(!AdFrequencyPolicy.CanShowInterstitial(cfg, t3, out reason),
            "Blocked when fewer than 3 levels completed");

        // 4. Cooldown < 180s since last interstitial
        var t4 = BaseEligible();
        t4.HasShownInterstitialThisSession = true;
        t4.SecondsSinceLastInterstitial = 90f;
        t4.InterstitialsShownThisSession = 1;
        Assert(!AdFrequencyPolicy.CanShowInterstitial(cfg, t4, out reason),
            "Blocked when less than 180s since last interstitial");

        // 5. Session cap reached (3/3)
        var t5 = BaseEligible();
        t5.InterstitialsShownThisSession = 3;
        Assert(!AdFrequencyPolicy.CanShowInterstitial(cfg, t5, out reason),
            "Blocked when session cap (3) reached");

        // 6. Launch / menu / restart / level fail / gameplay / multiplayer blocked
        foreach (InterstitialBreakType bt in new[]
        {
            InterstitialBreakType.Launch,
            InterstitialBreakType.MenuNavigation,
            InterstitialBreakType.Restart,
            InterstitialBreakType.LevelFail,
            InterstitialBreakType.Gameplay,
            InterstitialBreakType.Multiplayer
        })
        {
            var tb = BaseEligible();
            tb.BreakType = bt;
            Assert(!AdFrequencyPolicy.CanShowInterstitial(cfg, tb, out reason),
                $"Blocked on {bt}");
        }

        // 7. Multiplayer context & active gameplay flags
        var t7a = BaseEligible(); t7a.IsMultiplayerContext = true;
        Assert(!AdFrequencyPolicy.CanShowInterstitial(cfg, t7a, out reason), "Blocked when IsMultiplayerContext=true");
        var t7b = BaseEligible(); t7b.IsGameplayActive = true;
        Assert(!AdFrequencyPolicy.CanShowInterstitial(cfg, t7b, out reason), "Blocked when IsGameplayActive=true");

        // 8. Ads removed & offline & not ready & consecutive ad cooldown
        var t8a = BaseEligible(); t8a.AdsRemoved = true;
        Assert(!AdFrequencyPolicy.CanShowInterstitial(cfg, t8a, out reason), "Blocked when AdsRemoved=true");
        var t8b = BaseEligible(); t8b.IsOnline = false;
        Assert(!AdFrequencyPolicy.CanShowInterstitial(cfg, t8b, out reason), "Blocked when offline");
        var t8c = BaseEligible(); t8c.IsAdLoadedAndReady = false;
        Assert(!AdFrequencyPolicy.CanShowInterstitial(cfg, t8c, out reason), "Blocked when ad not ready");
        var t8d = BaseEligible(); t8d.HasClosedRewardedAdThisSession = true; t8d.SecondsSinceLastRewardedAd = 20f;
        Assert(!AdFrequencyPolicy.CanShowInterstitial(cfg, t8d, out reason), "Blocked within 60s of rewarded ad");
        var t8e = BaseEligible(); t8e.IsAnyFullScreenAdShowing = true;
        Assert(!AdFrequencyPolicy.CanShowInterstitial(cfg, t8e, out reason), "Blocked when another full-screen ad is showing");

        // 9. Banner blocked by default & during gameplay/multiplayer
        Assert(!AdFrequencyPolicy.CanShowBanner(cfg, false, false, false, out reason), "Banners disabled by default");
        cfg.enableBanners = true;
        Assert(!AdFrequencyPolicy.CanShowBanner(cfg, false, true, false, out reason), "Banners blocked during gameplay");
        Assert(!AdFrequencyPolicy.CanShowBanner(cfg, false, false, true, out reason), "Banners blocked in multiplayer");
        Assert(!AdFrequencyPolicy.CanShowBanner(cfg, true, false, false, out reason), "Banners blocked when AdsRemoved=true");
        Assert(AdFrequencyPolicy.CanShowBanner(cfg, false, false, false, out reason), "Banners allowed in menu when explicitly enabled");

        // 10. Smart preload avoids launch spam
        Assert(!AdFrequencyPolicy.ShouldPreloadInterstitial(cfg, false, false, 0, 0, 5f),
            "Smart preload does NOT fire at launch (0 levels, 5s)");
        Assert(AdFrequencyPolicy.ShouldPreloadInterstitial(cfg, false, false, 0, 2, 160f),
            "Smart preload fires when approaching eligibility (2 levels, 160s)");
        Assert(!AdFrequencyPolicy.ShouldPreloadInterstitial(cfg, true, false, 0, 3, 300f),
            "Smart preload blocked when AdsRemoved=true");
        Assert(!AdFrequencyPolicy.ShouldPreloadInterstitial(cfg, false, true, 0, 3, 300f),
            "Smart preload blocked in multiplayer");
        Assert(!AdFrequencyPolicy.ShouldPreloadInterstitial(cfg, false, false, 3, 6, 600f),
            "Smart preload blocked when session cap reached");

        // 11. Exponential backoff
        Assert(Math.Abs(AdFrequencyPolicy.ComputeRetryDelaySeconds(cfg, 1) - 5f) < 0.01f, "Backoff #1 = 5s");
        Assert(Math.Abs(AdFrequencyPolicy.ComputeRetryDelaySeconds(cfg, 2) - 10f) < 0.01f, "Backoff #2 = 10s");
        Assert(Math.Abs(AdFrequencyPolicy.ComputeRetryDelaySeconds(cfg, 3) - 20f) < 0.01f, "Backoff #3 = 20s");
        Assert(Math.Abs(AdFrequencyPolicy.ComputeRetryDelaySeconds(cfg, 10) - 120f) < 0.01f, "Backoff capped at 120s");

        // 12. Child safety defaults (TFCD and TFUA must NOT both be true simultaneously!)
        Assert(cfg.enforceChildDirectedTreatment, "Default enforceChildDirectedTreatment = true");
        Assert(!cfg.enforceUnderAgeOfConsent, "Default enforceUnderAgeOfConsent = false (no TFCD+TFUA conflict)");
        Assert(cfg.disablePersonalizedAds, "Default disablePersonalizedAds = true");
        Assert(cfg.disablePublisherFirstPartyId, "Default disablePublisherFirstPartyId = true");
        Assert(cfg.maxAdContentRating == AdContentRatingLevel.G, "Default maxAdContentRating = G");
        Assert(!cfg.allowSharedAdUnitIdsFallbackOnIOS, "Default allowSharedAdUnitIdsFallbackOnIOS = false");

        UnityEngine.Object.DestroyImmediate(cfg);

        if (failed == 0)
        {
            Debug.Log($"<color=#00ff66><b>[AdPolicyTest] ALL {passed} TESTS PASSED!</b></color>");
        }
        else
        {
            Debug.LogError($"[AdPolicyTest] {passed} passed, {failed} FAILED.");
        }
    }

    [MenuItem("Shoot-X/Ads/Enable Temporary Interstitial Test Mode")]
    public static void EnableTemporaryTestMode()
    {
        var config = Resources.Load<AdSystemConfig>(AdSystemConfig.ResourcePath);
        if (config == null) { Debug.LogError("[AdSystemEditor] AdSystemConfig.asset not found."); return; }

        config.enableTemporaryTestFrequencyOverride = true;
        config.testInitialSessionGraceSeconds = 3f;
        config.testMinSecondsBetweenInterstitials = 3f;
        config.testMinLevelsCompletedBetweenInterstitials = 1;
        config.testMaxInterstitialsPerSession = 10;
        config.testCooldownAfterRewardedAdSeconds = 3f;
        config.testPreloadGraceLeadSeconds = 3f;
        config.testPreloadLevelsRemainingThreshold = 1;
        EditorUtility.SetDirty(config);
        AssetDatabase.SaveAssets();
        Debug.Log("<color=#ffd700><b>[AdSystemEditor] Temporary Test Mode ENABLED (Editor/Dev Builds only: 3s grace, 3s cooldown, 1 level, 10/session, Google Test Ads). Disable before release!</b></color>");
    }

    [MenuItem("Shoot-X/Ads/Disable Test Mode (Restore Production Frequency)")]
    public static void DisableTemporaryTestMode()
    {
        var config = Resources.Load<AdSystemConfig>(AdSystemConfig.ResourcePath);
        if (config == null) { Debug.LogError("[AdSystemEditor] AdSystemConfig.asset not found."); return; }

        config.enableTemporaryTestFrequencyOverride = false;
        EditorUtility.SetDirty(config);
        AssetDatabase.SaveAssets();
        Debug.Log("<color=#00ff66><b>[AdSystemEditor] Test Mode DISABLED — Production frequency restored (180s grace, 180s cooldown, 3 levels, 3/session).</b></color>");
    }

    [MenuItem("Shoot-X/Ads/Log Current Interstitial Diagnostics")]
    public static void LogCurrentDiagnostics()
    {
        if (GameAdManager.Instance == null)
        {
            Debug.LogWarning("[AdSystemDiagnostics] Enter Play Mode to inspect live GameAdManager state.");
            return;
        }

        var mgr = GameAdManager.Instance;
        var cfg = mgr.Config;
        bool eligible = mgr.CanShowInterstitialNow(out string reason, InterstitialBreakType.LevelComplete);
        Debug.Log(
            $"[AdSystemDiagnostics] SDKInit={mgr.IsSdkInitialized} | TestAds={mgr.IsUsingTestAds} | TempTestFreq={cfg.IsTemporaryTestFrequencyActive} | " +
            $"Session={mgr.SessionElapsedSeconds:F1}s/{cfg.EffectiveInitialSessionGraceSeconds:F1}s | " +
            $"Levels={mgr.LevelsCompletedSinceLastInterstitial}/{cfg.EffectiveMinLevelsCompletedBetweenInterstitials} | " +
            $"Shown={mgr.InterstitialsShownThisSession}/{cfg.EffectiveMaxInterstitialsPerSession} | " +
            $"InterstitialReady={mgr.IsInterstitialAdReady} | Online={mgr.IsOnline} | AdsRemoved={mgr.AreAdsRemoved} | Multiplayer={mgr.IsInMultiplayerContext} | " +
            $"Eligible={eligible} | Reason='{reason}'");
    }
}
#endif
