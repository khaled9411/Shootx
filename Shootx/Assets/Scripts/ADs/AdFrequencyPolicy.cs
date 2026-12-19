using System;
using UnityEngine;

public enum InterstitialBreakType
{
    LevelComplete,
    LevelFail,
    Launch,
    MenuNavigation,
    Restart,
    Gameplay,
    Multiplayer
}

public struct InterstitialEligibilityInput
{
    public bool AdsRemoved;
    public bool IsGameplayActive;
    public bool IsMultiplayerContext;
    public bool IsAnyFullScreenAdShowing;
    public bool IsAdLoadedAndReady;
    public bool IsOnline;
    public InterstitialBreakType BreakType;
    public float SessionElapsedSeconds;
    public bool HasShownInterstitialThisSession;
    public float SecondsSinceLastInterstitial;
    public bool HasClosedRewardedAdThisSession;
    public float SecondsSinceLastRewardedAd;
    public int LevelsCompletedSinceLastInterstitial;
    public int InterstitialsShownThisSession;
}

/// <summary>
/// Pure, deterministic policy evaluator for interstitial frequency capping
/// and exponential retry backoff. Kept decoupled from native SDK calls for easy testing.
/// </summary>
public static class AdFrequencyPolicy
{
    public static bool CanShowInterstitial(
        AdSystemConfig config,
        InterstitialEligibilityInput input,
        out string reason)
    {
        if (config == null)
        {
            reason = "AdSystemConfig is null.";
            return false;
        }

        if (input.AdsRemoved)
        {
            reason = "Ads have been removed by player purchase.";
            return false;
        }

        if (input.IsAnyFullScreenAdShowing)
        {
            reason = "Another full-screen ad is currently active.";
            return false;
        }

        if (input.IsMultiplayerContext && !config.allowInterstitialsInMultiplayer)
        {
            reason = "Interstitials are blocked during multiplayer or restricted scenes.";
            return false;
        }

        if (input.IsGameplayActive && !config.allowInterstitialsDuringGameplay)
        {
            reason = "Interstitials are blocked during active gameplay.";
            return false;
        }

        switch (input.BreakType)
        {
            case InterstitialBreakType.Launch:
                if (!config.allowInterstitialsOnLaunch)
                {
                    reason = "Interstitials are blocked on game launch.";
                    return false;
                }
                break;

            case InterstitialBreakType.MenuNavigation:
                if (!config.allowInterstitialsOnMenuNavigation)
                {
                    reason = "Interstitials are blocked during menu navigation.";
                    return false;
                }
                break;

            case InterstitialBreakType.Restart:
                if (!config.allowInterstitialsOnRestart)
                {
                    reason = "Interstitials are blocked when restarting a level.";
                    return false;
                }
                break;

            case InterstitialBreakType.LevelFail:
                if (!config.allowInterstitialOnLevelFail)
                {
                    reason = "Interstitials are blocked on level failure.";
                    return false;
                }
                break;

            case InterstitialBreakType.Gameplay:
                if (!config.allowInterstitialsDuringGameplay)
                {
                    reason = "Interstitials are blocked during active gameplay.";
                    return false;
                }
                break;

            case InterstitialBreakType.Multiplayer:
                if (!config.allowInterstitialsInMultiplayer)
                {
                    reason = "Interstitials are blocked during multiplayer.";
                    return false;
                }
                break;

            case InterstitialBreakType.LevelComplete:
                if (!config.allowInterstitialOnLevelComplete)
                {
                    reason = "Interstitials are disabled on level completion.";
                    return false;
                }
                break;
        }

        int maxPerSession = config.EffectiveMaxInterstitialsPerSession;
        if (input.InterstitialsShownThisSession >= maxPerSession)
        {
            reason = $"Session cap reached ({input.InterstitialsShownThisSession}/{maxPerSession}).";
            return false;
        }

        float graceSeconds = config.EffectiveInitialSessionGraceSeconds;
        if (input.SessionElapsedSeconds < graceSeconds)
        {
            reason = $"Initial session grace period active ({input.SessionElapsedSeconds:F1}s / {graceSeconds:F1}s).";
            return false;
        }

        float minInterval = config.EffectiveMinSecondsBetweenInterstitials;
        if (input.HasShownInterstitialThisSession &&
            input.SecondsSinceLastInterstitial < minInterval)
        {
            reason = $"Interstitial cooldown active ({input.SecondsSinceLastInterstitial:F1}s / {minInterval:F1}s).";
            return false;
        }

        float postRewardedCooldown = config.EffectiveCooldownAfterRewardedAdSeconds;
        if (input.HasClosedRewardedAdThisSession &&
            input.SecondsSinceLastRewardedAd < postRewardedCooldown)
        {
            reason = $"Post-rewarded-ad cooldown active ({input.SecondsSinceLastRewardedAd:F1}s / {postRewardedCooldown:F1}s).";
            return false;
        }

        int minLevels = config.EffectiveMinLevelsCompletedBetweenInterstitials;
        if (input.LevelsCompletedSinceLastInterstitial < minLevels)
        {
            reason = $"Not enough completed levels ({input.LevelsCompletedSinceLastInterstitial}/{minLevels}).";
            return false;
        }

        if (!input.IsOnline)
        {
            reason = "No internet connectivity.";
            return false;
        }

        if (!input.IsAdLoadedAndReady)
        {
            reason = "Interstitial ad is not loaded or ready.";
            return false;
        }

        reason = "Eligible.";
        return true;
    }

    public static bool ShouldPreloadInterstitial(
        AdSystemConfig config,
        bool adsRemoved,
        bool isMultiplayerContext,
        int interstitialsShownThisSession,
        int levelsCompletedSinceLastInterstitial,
        float sessionElapsedSeconds)
    {
        if (config == null || adsRemoved || isMultiplayerContext)
            return false;

        if (!config.allowInterstitialOnLevelComplete && !config.allowInterstitialOnLevelFail)
            return false;

        if (interstitialsShownThisSession >= config.EffectiveMaxInterstitialsPerSession)
            return false;

        if (!config.smartPreloadInterstitials)
            return true;

        int minLevels = config.EffectiveMinLevelsCompletedBetweenInterstitials;
        int levelThreshold = config.EffectivePreloadLevelsRemainingThreshold;
        int levelTrigger = Mathf.Max(0, minLevels - levelThreshold);
        float graceSeconds = config.EffectiveInitialSessionGraceSeconds;
        float graceLead = config.EffectivePreloadGraceLeadSeconds;
        float graceTrigger = Mathf.Max(0f, graceSeconds - graceLead);

        bool closeToLevelThreshold = levelsCompletedSinceLastInterstitial >= levelTrigger;
        bool closeToGraceEnd = sessionElapsedSeconds >= graceTrigger;

        return closeToLevelThreshold && closeToGraceEnd;
    }

    public static bool CanShowBanner(
        AdSystemConfig config,
        bool adsRemoved,
        bool isGameplayActive,
        bool isMultiplayerContext,
        out string reason)
    {
        if (config == null || !config.enableBanners)
        {
            reason = "Banners are disabled in AdSystemConfig.";
            return false;
        }

        if (adsRemoved)
        {
            reason = "Ads have been removed by player purchase.";
            return false;
        }

        if (isMultiplayerContext && !config.allowBannersInMultiplayer)
        {
            reason = "Banners are blocked in multiplayer or restricted scenes.";
            return false;
        }

        if (isGameplayActive && !config.allowBannersDuringGameplay)
        {
            reason = "Banners are blocked during active gameplay.";
            return false;
        }

        reason = "Eligible.";
        return true;
    }

    public static float ComputeRetryDelaySeconds(AdSystemConfig config, int consecutiveFailureCount)
    {
        if (config == null) return 30f;
        int exponent = Mathf.Max(0, consecutiveFailureCount - 1);
        double raw = config.initialRetryDelaySeconds * Math.Pow(config.retryBackoffMultiplier, exponent);
        return Mathf.Clamp((float)raw, config.initialRetryDelaySeconds, config.maxRetryDelaySeconds);
    }
}
