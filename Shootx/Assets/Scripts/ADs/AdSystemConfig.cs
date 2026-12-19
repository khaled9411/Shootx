using System;
using System.Collections.Generic;
using UnityEngine;

public enum AdContentRatingLevel
{
    G = 0,
    PG = 1,
    T = 2,
    MA = 3
}

/// <summary>
/// Centralized advertising, frequency capping, retry, and child-safety configuration
/// for Shoot-X | Volt. Loaded from Resources/AdSystemConfig.asset at runtime.
/// </summary>
[CreateAssetMenu(fileName = "AdSystemConfig", menuName = "Shoot-X/Ads/Ad System Config")]
public class AdSystemConfig : ScriptableObject
{
    public const string ResourcePath = "AdSystemConfig";

    // Official Google AdMob test ad unit IDs (safe for development & testing)
    public const string TestAndroidBannerId = "ca-app-pub-3940256099942544/6300978111";
    public const string TestAndroidInterstitialId = "ca-app-pub-3940256099942544/1033173712";
    public const string TestAndroidRewardedId = "ca-app-pub-3940256099942544/5224354917";

    public const string TestIOSBannerId = "ca-app-pub-3940256099942544/2934735716";
    public const string TestIOSInterstitialId = "ca-app-pub-3940256099942544/4411468910";
    public const string TestIOSRewardedId = "ca-app-pub-3940256099942544/1712485313";

    [Header("=== Production Android Ad Unit IDs ===")]
    public string androidBannerId = "ca-app-pub-8291738977037870/1235947238";
    public string androidInterstitialId = "ca-app-pub-8291738977037870/5833667794";
    public string androidRewardedId = "ca-app-pub-8291738977037870/9932310465";

    [Header("=== Production iOS Ad Unit IDs (Recommended Before iOS Release) ===")]
    [Tooltip("Dedicated iOS AdMob ad unit IDs created under the iOS AdMob App ID. Google does not officially support sharing Android ad unit IDs across platforms.")]
    public string iosBannerId = "";
    public string iosInterstitialId = "";
    public string iosRewardedId = "";
    [Tooltip("Legacy compatibility switch. When false (recommended), empty iOS ad unit IDs will NOT fall back to Android IDs. Enable ONLY if you intentionally accept cross-platform ID risks.")]
    public bool allowSharedAdUnitIdsFallbackOnIOS = false;

    [Header("=== Test Mode Safety ===")]
    [Tooltip("Always use Google's official test ad unit IDs in the Unity Editor.")]
    public bool useTestAdsInEditor = true;
    [Tooltip("Use Google's official test ad unit IDs in Development Builds.")]
    public bool useTestAdsInDevelopmentBuilds = true;
    [Tooltip("Force test ad unit IDs in all builds (e.g., internal QA builds). Disable for store releases.")]
    public bool forceTestAdsInAllBuilds = false;
    [Tooltip("Optional AdMob test device IDs for testing on physical devices.")]
    public List<string> testDeviceIds = new List<string>();

    [Header("=== Interstitial Frequency Limits ===")]
    [Tooltip("Seconds from session start before any interstitial may appear (default: 180s / 3 min).")]
    [Min(0f)] public float initialSessionGraceSeconds = 180f;
    [Tooltip("Minimum seconds between two interstitial impressions (default: 180s / 3 min).")]
    [Min(0f)] public float minSecondsBetweenInterstitials = 180f;
    [Tooltip("Minimum completed single-player levels required since the last interstitial (default: 3).")]
    [Min(1)] public int minLevelsCompletedBetweenInterstitials = 3;
    [Tooltip("Maximum number of interstitial ads shown in a single session (default: 3).")]
    [Min(0)] public int maxInterstitialsPerSession = 3;
    [Tooltip("Minimum cooldown after a rewarded ad closes before an interstitial may show (prevents back-to-back ads).")]
    [Min(0f)] public float cooldownAfterRewardedAdSeconds = 60f;

    [Header("=== Interstitial Placement Guards ===")]
    public bool allowInterstitialOnLevelComplete = true;
    public bool allowInterstitialOnLevelFail = false;
    public bool allowInterstitialsDuringGameplay = false;
    public bool allowInterstitialsInMultiplayer = false;
    public bool allowInterstitialsOnLaunch = false;
    public bool allowInterstitialsOnMenuNavigation = false;
    public bool allowInterstitialsOnRestart = false;

    [Header("=== Banner Settings ===")]
    [Tooltip("Disabled by default to keep gameplay and UI clean.")]
    public bool enableBanners = false;
    public bool allowBannersDuringGameplay = false;
    public bool allowBannersInMultiplayer = false;

    [Header("=== Rewarded Ad Settings ===")]
    public bool enableRewardedAds = true;
    public bool preloadRewardedAdOnStart = true;
    [Min(3f)] public float rewardedLoadTimeoutSeconds = 10f;
    [Min(30f)] public float rewardedShowSafetyTimeoutSeconds = 120f;

    [Header("=== Preloading & Exponential Backoff Retry ===")]
    [Tooltip("If true, interstitials are only preloaded once the player is close to being eligible, avoiding wasted launch requests.")]
    public bool smartPreloadInterstitials = true;
    [Min(0)] public int preloadInterstitialLevelsRemainingThreshold = 1;
    [Tooltip("Seconds before initialSessionGraceSeconds ends to begin smart preloading (replaces any hardcoded 30s lead time).")]
    [Min(0f)] public float preloadGraceLeadSeconds = 30f;
    [Min(1f)] public float initialRetryDelaySeconds = 5f;
    [Min(10f)] public float maxRetryDelaySeconds = 120f;
    [Min(1.1f)] public float retryBackoffMultiplier = 2f;
    [Min(0)] public int maxConsecutiveLoadRetries = 5;

    [Header("=== Temporary Test Frequency Override (Editor / Dev Build Only) ===")]
    [Tooltip("When TRUE in the Unity Editor or Development Builds, uses the fast test thresholds below with official Google test ads. Ignored automatically in release builds.")]
    public bool enableTemporaryTestFrequencyOverride = false;
    [Min(0f)] public float testInitialSessionGraceSeconds = 3f;
    [Min(0f)] public float testMinSecondsBetweenInterstitials = 3f;
    [Min(1)] public int testMinLevelsCompletedBetweenInterstitials = 1;
    [Min(1)] public int testMaxInterstitialsPerSession = 10;
    [Min(0f)] public float testCooldownAfterRewardedAdSeconds = 3f;
    [Min(0f)] public float testPreloadGraceLeadSeconds = 3f;
    [Min(0)] public int testPreloadLevelsRemainingThreshold = 1;

    [Header("=== Child Safety & Privacy (Target Audience: 9-12 and Older) ===")]
    [Tooltip("Sets TagForChildDirectedTreatment.True before SDK initialization (COPPA / Google Play Families). Mutually exclusive with enforceUnderAgeOfConsent per Google docs.")]
    public bool enforceChildDirectedTreatment = true;
    [Tooltip("Sets TagForUnderAgeOfConsent.True before SDK initialization. Leave FALSE when enforceChildDirectedTreatment is TRUE — Google forbids setting both TFCD and TFUA to true simultaneously.")]
    public bool enforceUnderAgeOfConsent = false;
    [Tooltip("Maximum ad content rating requested from AdMob. Use G for audiences that include children 9-12.")]
    public AdContentRatingLevel maxAdContentRating = AdContentRatingLevel.G;
    [Tooltip("Disables personalized advertising via PublisherPrivacyPersonalizationState.Disabled and npa=1 extra.")]
    public bool disablePersonalizedAds = true;
    [Tooltip("Disables Google Publisher First-Party ID to minimize identifier collection.")]
    public bool disablePublisherFirstPartyId = true;
    [Tooltip("Calls MobileAds.SetiOSAppPauseOnBackground(true) so Unity pauses cleanly during full-screen iOS ads.")]
    public bool pauseIOSAppOnBackground = true;

    [Header("=== Audio & TimeScale Handling ===")]
    public bool muteAudioDuringFullScreenAds = true;
    public bool pauseTimeScaleDuringSinglePlayerAds = true;

    [Header("=== Multiplayer / Restricted Scene Names ===")]
    public List<string> restrictedSceneNames = new List<string>
    {
        "Auth",
        "MainMultiplayer",
        "MultiplayerMenu",
        "MultiplayerLobby"
    };

    [Header("=== Diagnostics ===")]
    public bool enableVerboseLogs = true;

    public bool IsTemporaryTestFrequencyActive
    {
        get
        {
#if UNITY_EDITOR
            return enableTemporaryTestFrequencyOverride;
#else
            return Debug.isDebugBuild && enableTemporaryTestFrequencyOverride;
#endif
        }
    }

    public float EffectiveInitialSessionGraceSeconds =>
        IsTemporaryTestFrequencyActive ? testInitialSessionGraceSeconds : initialSessionGraceSeconds;

    public float EffectiveMinSecondsBetweenInterstitials =>
        IsTemporaryTestFrequencyActive ? testMinSecondsBetweenInterstitials : minSecondsBetweenInterstitials;

    public int EffectiveMinLevelsCompletedBetweenInterstitials =>
        IsTemporaryTestFrequencyActive ? testMinLevelsCompletedBetweenInterstitials : minLevelsCompletedBetweenInterstitials;

    public int EffectiveMaxInterstitialsPerSession =>
        IsTemporaryTestFrequencyActive ? testMaxInterstitialsPerSession : maxInterstitialsPerSession;

    public float EffectiveCooldownAfterRewardedAdSeconds =>
        IsTemporaryTestFrequencyActive ? testCooldownAfterRewardedAdSeconds : cooldownAfterRewardedAdSeconds;

    public float EffectivePreloadGraceLeadSeconds =>
        IsTemporaryTestFrequencyActive ? testPreloadGraceLeadSeconds : preloadGraceLeadSeconds;

    public int EffectivePreloadLevelsRemainingThreshold =>
        IsTemporaryTestFrequencyActive ? testPreloadLevelsRemainingThreshold : preloadInterstitialLevelsRemainingThreshold;

    public bool ShouldUseTestAds()
    {
        if (forceTestAdsInAllBuilds) return true;
        if (IsTemporaryTestFrequencyActive) return true;
#if UNITY_EDITOR
        if (useTestAdsInEditor) return true;
#endif
        if (Debug.isDebugBuild && useTestAdsInDevelopmentBuilds) return true;
        return false;
    }

    public bool IsRestrictedScene(string sceneName)
    {
        if (string.IsNullOrEmpty(sceneName) || restrictedSceneNames == null) return false;
        for (int i = 0; i < restrictedSceneNames.Count; i++)
        {
            if (string.Equals(restrictedSceneNames[i], sceneName, StringComparison.OrdinalIgnoreCase))
                return true;
        }
        return false;
    }

    public List<string> GetValidationWarnings()
    {
        var warnings = new List<string>();

        if (string.IsNullOrWhiteSpace(androidInterstitialId))
            warnings.Add("Android Interstitial Ad Unit ID is empty.");
        if (string.IsNullOrWhiteSpace(androidRewardedId))
            warnings.Add("Android Rewarded Ad Unit ID is empty.");

        if (string.IsNullOrWhiteSpace(iosInterstitialId))
            warnings.Add(allowSharedAdUnitIdsFallbackOnIOS
                ? "iOS Interstitial Ad Unit ID is empty; using Android ID fallback (NOT recommended by Google AdMob — provide a dedicated iOS ad unit ID)."
                : "iOS Interstitial Ad Unit ID is empty. iOS interstitial ads will be skipped until a dedicated iOS ad unit ID is provided (or allowSharedAdUnitIdsFallbackOnIOS is enabled).");
        if (string.IsNullOrWhiteSpace(iosRewardedId))
            warnings.Add(allowSharedAdUnitIdsFallbackOnIOS
                ? "iOS Rewarded Ad Unit ID is empty; using Android ID fallback (NOT recommended by Google AdMob — provide a dedicated iOS ad unit ID)."
                : "iOS Rewarded Ad Unit ID is empty. iOS rewarded ads will be skipped until a dedicated iOS ad unit ID is provided (or allowSharedAdUnitIdsFallbackOnIOS is enabled).");
        if (enableBanners && string.IsNullOrWhiteSpace(iosBannerId))
            warnings.Add("Banners are enabled but iOS Banner Ad Unit ID is empty.");

        if (enforceChildDirectedTreatment && enforceUnderAgeOfConsent)
            warnings.Add("Both enforceChildDirectedTreatment (TFCD) and enforceUnderAgeOfConsent (TFUA) are TRUE. Per Google docs, they must NOT be set true simultaneously; TFCD takes precedence.");

        if (enableTemporaryTestFrequencyOverride)
            warnings.Add("enableTemporaryTestFrequencyOverride is TRUE (active in Editor & Development Builds only; ignored in release builds). Disable after QA testing.");

        if (forceTestAdsInAllBuilds)
            warnings.Add("forceTestAdsInAllBuilds is TRUE. Disable before publishing a production store build.");

        if (!enforceChildDirectedTreatment)
            warnings.Add("enforceChildDirectedTreatment is FALSE while declared target audience includes 9-12. Ensure a compliant neutral age screen is implemented before enabling non-child-directed requests.");

        if (!disablePersonalizedAds)
            warnings.Add("disablePersonalizedAds is FALSE while declared target audience includes 9-12. Children must not receive personalized ads.");

        if (maxAdContentRating != AdContentRatingLevel.G)
            warnings.Add($"maxAdContentRating is {maxAdContentRating} (recommended: G for audiences including players aged 9-12).");

        if (initialSessionGraceSeconds < 180f)
            warnings.Add($"initialSessionGraceSeconds is {initialSessionGraceSeconds}s (recommended default: >= 180s).");

        if (minSecondsBetweenInterstitials < 180f)
            warnings.Add($"minSecondsBetweenInterstitials is {minSecondsBetweenInterstitials}s (recommended default: >= 180s).");

        if (minLevelsCompletedBetweenInterstitials < 3)
            warnings.Add($"minLevelsCompletedBetweenInterstitials is {minLevelsCompletedBetweenInterstitials} (recommended default: >= 3).");

        if (maxInterstitialsPerSession > 3)
            warnings.Add($"maxInterstitialsPerSession is {maxInterstitialsPerSession} (recommended default: <= 3).");

        if (allowInterstitialsDuringGameplay)
            warnings.Add("allowInterstitialsDuringGameplay is TRUE (should be FALSE).");
        if (allowInterstitialsInMultiplayer)
            warnings.Add("allowInterstitialsInMultiplayer is TRUE (should be FALSE).");
        if (allowInterstitialsOnLaunch)
            warnings.Add("allowInterstitialsOnLaunch is TRUE (should be FALSE).");
        if (allowInterstitialsOnMenuNavigation)
            warnings.Add("allowInterstitialsOnMenuNavigation is TRUE (should be FALSE).");
        if (allowInterstitialsOnRestart)
            warnings.Add("allowInterstitialsOnRestart is TRUE (should be FALSE).");

        return warnings;
    }
}
