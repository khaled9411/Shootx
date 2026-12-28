using GoogleMobileAds.Api;
using System;
using System.Collections;
using System.Collections.Concurrent;
using System.Collections.Generic;
using Unity.Netcode;
using UnityEngine;
using UnityEngine.SceneManagement;

public enum RewardedAdState
{
    Idle,
    Loading,
    Ready,
    Showing,
    Closed,
    Failed
}

public class GameAdManager : MonoBehaviour
{
    public static GameAdManager Instance { get; private set; }

    // Preserved Inspector fields for full scene serialization compatibility (Main.unity)
    [Header("=== Android Ad Unit IDs (Fallback / Legacy Scene Fields) ===")]
    [SerializeField] private string bannerId = "ca-app-pub-8291738977037870/1235947238";
    [SerializeField] private string interstitialId = "ca-app-pub-8291738977037870/5833667794";
    [SerializeField] private string rewardedId = "ca-app-pub-8291738977037870/9932310465";

    [Header("=== iOS Ad Unit IDs (Fallback / Legacy Scene Fields) ===")]
    [SerializeField] private string bannerIdIOS = "";
    [SerializeField] private string interstitialIdIOS = "";
    [SerializeField] private string rewardedIdIOS = "";

    [Header("=== Legacy Interstitial Settings (Superseded by AdSystemConfig) ===")]
#pragma warning disable 0414
    [SerializeField] private float autoInterstitialInterval = 180f;
    [SerializeField] private bool startAutoInterstitialOnStart = false;
#pragma warning restore 0414

    [Header("=== Centralized Configuration ===")]
    [Tooltip("Optional explicit reference. If unset, loads Resources/AdSystemConfig.asset automatically.")]
    [SerializeField] private AdSystemConfig adSystemConfig;

    // Events for UI lifecycle synchronization
    public static event Action OnRewardedAdOpened;
    public static event Action OnRewardedAdClosed;
    public static event Action OnInterstitialAdOpened;
    public static event Action OnInterstitialAdClosed;

    // Main-thread dispatch queue for thread-safe AdMob SDK callbacks
    private readonly ConcurrentQueue<Action> _mainThreadQueue = new ConcurrentQueue<Action>();

    // SDK initialization state
    private bool _isInitializingSdk = false;
    private bool _isSdkInitialized = false;
    private bool _sdkInitFailed = false;
    private bool _isChildOrUnknownAge = true;

    // Session & frequency tracking
    private float _sessionElapsedSeconds = 0f;
    private int _levelsCompletedSinceLastInterstitial = 0;
    private int _interstitialsShownThisSession = 0;
    private bool _hasShownInterstitialThisSession = false;
    private float _lastInterstitialTime = -9999f;
    private bool _hasClosedRewardedAdThisSession = false;
    private float _lastRewardedAdClosedTime = -9999f;
    private bool _isAppPaused = false;
    private bool _isAppFocused = true;
    private bool _hasCapturedAudioState = false;
    private bool _previousAudioListenerPause = false;
    private bool _hasCapturedTimeScale = false;
    private float _previousTimeScale = 1f;
    private string _activeSceneName = "";
    private int _lastCompletedDisplayLevel = -1;
    private bool _missingBannerIdLogged = false;
    private bool _missingInterstitialIdLogged = false;
    private bool _missingRewardedIdLogged = false;
    private Action _pendingInterstitialClosedCallback = null;

    // Banner state
    private BannerView _bannerView;
    private bool _bannerVisible = false;
    private bool _isBannerLoading = false;

    // Interstitial state
    private InterstitialAd _interstitialAd;
    private bool _isInterstitialLoading = false;
    private bool _isInterstitialShowing = false;
    private bool _interstitialOpenedRecorded = false;
    private int _interstitialRetryCount = 0;
    private Coroutine _interstitialRetryCoroutine = null;
    private Coroutine _interstitialSafetyWatchdogCoroutine = null;

    // Rewarded state
    private RewardedAd _rewardedAd;
    private RewardedAdState _rewardedAdState = RewardedAdState.Idle;
    private bool _isRewardedLoading = false;
    private int _rewardedRetryCount = 0;
    private Coroutine _rewardedRetryCoroutine = null;
    private readonly List<Action<bool>> _pendingRewardedLoadCallbacks = new List<Action<bool>>();
    private string _activeOperationId = null;
    private bool _currentRewardEarned = false;
    private bool _rewardedOpFinalized = false;
    private Action<bool> _pendingRewardedCallback = null;
    private Coroutine _activeWatchdogCoroutine = null;

    // Runtime-only config fallback when Resources asset is absent
    private AdSystemConfig _runtimeFallbackConfig;

    // Diagnostic & public properties
    public AdSystemConfig Config
    {
        get
        {
            if (adSystemConfig != null) return adSystemConfig;
            adSystemConfig = Resources.Load<AdSystemConfig>(AdSystemConfig.ResourcePath);
            if (adSystemConfig == null)
            {
                if (_runtimeFallbackConfig == null)
                {
                    _runtimeFallbackConfig = ScriptableObject.CreateInstance<AdSystemConfig>();
                    _runtimeFallbackConfig.androidBannerId = bannerId;
                    _runtimeFallbackConfig.androidInterstitialId = interstitialId;
                    _runtimeFallbackConfig.androidRewardedId = rewardedId;
                    _runtimeFallbackConfig.iosBannerId = bannerIdIOS;
                    _runtimeFallbackConfig.iosInterstitialId = interstitialIdIOS;
                    _runtimeFallbackConfig.iosRewardedId = rewardedIdIOS;
                    Debug.LogWarning("[AdMob] Resources/AdSystemConfig.asset not found. Using safe default runtime configuration.");
                }
                return _runtimeFallbackConfig;
            }
            return adSystemConfig;
        }
    }

    public RewardedAdState CurrentRewardedAdState => _rewardedAdState;
    public bool IsRewardedAdReady => _rewardedAd != null && _rewardedAd.CanShowAd();
    public bool IsInterstitialAdReady => _interstitialAd != null && _interstitialAd.CanShowAd();
    public bool IsAnyFullScreenAdShowing => _isInterstitialShowing || _rewardedAdState == RewardedAdState.Showing;
    public bool IsSdkInitialized => _isSdkInitialized;
    public bool SdkInitFailed => _sdkInitFailed;
    public bool IsUsingTestAds => Config.ShouldUseTestAds();
    public bool AreAdsRemoved => (GameDataManager.Instance != null && GameDataManager.Instance.AdsRemoved) ||
                                 PlayerPrefs.GetInt("adsRemoved", 0) == 1;
    public bool IsOnline => Application.internetReachability != NetworkReachability.NotReachable;
    public bool IsInMultiplayerContext => CheckIsInMultiplayerContext();
    public float SessionElapsedSeconds => _sessionElapsedSeconds;
    public int LevelsCompletedSinceLastInterstitial => _levelsCompletedSinceLastInterstitial;
    public int InterstitialsShownThisSession => _interstitialsShownThisSession;

    // ===================================================================
    #region Unity Lifecycle
    // ===================================================================

    private void Awake()
    {
        if (Instance != null && Instance != this)
        {
            Destroy(gameObject);
            return;
        }

        Instance = this;
        DontDestroyOnLoad(gameObject);

        _activeSceneName = SceneManager.GetActiveScene().name;
        SceneManager.activeSceneChanged += OnActiveSceneChanged;

        // Enforce child-directed / age-appropriate defaults before any SDK call
        _isChildOrUnknownAge = Config.enforceChildDirectedTreatment;
    }

    private void Start()
    {
        LogValidationWarnings();
        InitializeMobileAds();
    }

    private void Update()
    {
        DrainMainThreadQueue();

        if (!_isAppPaused && (_isAppFocused || Application.isEditor))
        {
            _sessionElapsedSeconds += Time.unscaledDeltaTime;
        }

        // Smart preload check (never shows ads automatically!)
        if (_isSdkInitialized && !AreAdsRemoved && !IsInMultiplayerContext &&
            !_isInterstitialLoading && !IsInterstitialAdReady &&
            _interstitialRetryCoroutine == null && IsOnline &&
            _interstitialRetryCount < Config.maxConsecutiveLoadRetries &&
            HasConfiguredInterstitialId())
        {
            if (AdFrequencyPolicy.ShouldPreloadInterstitial(
                Config,
                AreAdsRemoved,
                IsInMultiplayerContext,
                _interstitialsShownThisSession,
                _levelsCompletedSinceLastInterstitial,
                _sessionElapsedSeconds))
            {
                LoadInterstitialAd();
            }
        }
    }

    private void OnApplicationPause(bool pauseStatus)
    {
        _isAppPaused = pauseStatus;

        if (!pauseStatus)
        {
            // Returned from background: recover audio/timeScale if no ad is showing
            if (!IsAnyFullScreenAdShowing && _activeOperationId == null)
            {
                RestoreAudioAndTimeScale();
            }

            TryResumePreloadingIfNeeded();
        }
    }

    private void OnApplicationFocus(bool hasFocus)
    {
        _isAppFocused = hasFocus;

        if (hasFocus && !IsAnyFullScreenAdShowing && _activeOperationId == null)
        {
            RestoreAudioAndTimeScale();
        }
    }

    private void OnDestroy()
    {
        if (Instance != this) return;

        SceneManager.activeSceneChanged -= OnActiveSceneChanged;

        StopAllRetryAndWatchdogCoroutines();
        DisposeBannerAd();
        DisposeInterstitialAd();
        DisposeRewardedAd();

        _pendingRewardedLoadCallbacks.Clear();
        _pendingRewardedCallback = null;
        _activeOperationId = null;

        var pendingInterstitialCb = _pendingInterstitialClosedCallback;
        _pendingInterstitialClosedCallback = null;

        RestoreAudioAndTimeScale();

        Instance = null;

        pendingInterstitialCb?.Invoke();
    }

    private void OnActiveSceneChanged(Scene previousScene, Scene newScene)
    {
        _activeSceneName = newScene.name;
        _lastCompletedDisplayLevel = -1;

        if (Config.IsRestrictedScene(_activeSceneName) || IsInMultiplayerContext)
        {
            HideBanner();
        }
    }

    #endregion

    // ===================================================================
    #region SDK Initialization & Child Safety
    // ===================================================================

    private void InitializeMobileAds()
    {
        if (_isSdkInitialized || _isInitializingSdk)
        {
            LogVerbose("[AdMob] Initialization skipped (already initialized or in progress).");
            return;
        }

        // If ads are removed AND rewarded ads are disabled, no need to initialize AdMob at all.
        if (AreAdsRemoved && !Config.enableRewardedAds)
        {
            LogVerbose("[AdMob] Ads removed and rewarded ads disabled. Skipping SDK initialization.");
            return;
        }

        _isInitializingSdk = true;

        ApplyChildSafetyConfiguration();

#if UNITY_IOS
        MobileAds.SetiOSAppPauseOnBackground(Config.pauseIOSAppOnBackground);
#endif

        LogVerbose($"[AdMob] Initializing Google Mobile Ads SDK (TestAds={IsUsingTestAds}, TempTestFreq={Config.IsTemporaryTestFrequencyActive}, Grace={Config.EffectiveInitialSessionGraceSeconds:F0}s, Cooldown={Config.EffectiveMinSecondsBetweenInterstitials:F0}s, Levels={Config.EffectiveMinLevelsCompletedBetweenInterstitials}, Cap={Config.EffectiveMaxInterstitialsPerSession}, ChildDirected={_isChildOrUnknownAge}, NPA={ShouldRequestNonPersonalizedAds()}, MaxRating={Config.maxAdContentRating})...");

        try
        {
            MobileAds.Initialize(initStatus =>
            {
                EnqueueMainThread(() =>
                {
                    _isInitializingSdk = false;
                    _isSdkInitialized = true;
                    _sdkInitFailed = false;
                    LogVerbose("[AdMob] Google Mobile Ads SDK initialized successfully.");

                    if (Config.enableRewardedAds && Config.preloadRewardedAdOnStart && IsOnline)
                    {
                        LoadRewardedAd();
                    }

                    // Do NOT unconditionally preload banner or interstitial on launch.
                    // Banners are disabled by default; interstitials smart-preload once approaching eligibility.
                    if (Config.enableBanners && !AreAdsRemoved && IsOnline)
                    {
                        LoadBannerAd();
                    }

                    if (!AreAdsRemoved && IsOnline && HasConfiguredInterstitialId())
                    {
                        if (!Config.smartPreloadInterstitials ||
                            AdFrequencyPolicy.ShouldPreloadInterstitial(
                                Config,
                                AreAdsRemoved,
                                IsInMultiplayerContext,
                                _interstitialsShownThisSession,
                                _levelsCompletedSinceLastInterstitial,
                                _sessionElapsedSeconds))
                        {
                            LoadInterstitialAd();
                        }
                    }
                });
            });
        }
        catch (Exception ex)
        {
            _isInitializingSdk = false;
            _sdkInitFailed = true;
            Debug.LogError($"[AdMob] SDK initialization exception: {ex.Message}");
        }
    }

    private void ApplyChildSafetyConfiguration()
    {
        AdSystemConfig cfg = Config;

        // Per official Google Mobile Ads docs, TFCD and TFUA must NOT both be set to true simultaneously.
        // For target audience 9-12 and older, TFCD takes precedence.
        bool useTfcd = _isChildOrUnknownAge || cfg.enforceChildDirectedTreatment;
        bool useTfua = !useTfcd && cfg.enforceUnderAgeOfConsent;

        var requestConfig = new RequestConfiguration
        {
            MaxAdContentRating = ToAdMobContentRating(cfg.maxAdContentRating),
            TagForChildDirectedTreatment = useTfcd
                ? TagForChildDirectedTreatment.True
                : TagForChildDirectedTreatment.Unspecified,
            TagForUnderAgeOfConsent = useTfua
                ? TagForUnderAgeOfConsent.True
                : TagForUnderAgeOfConsent.Unspecified,
            PublisherPrivacyPersonalizationState = ShouldRequestNonPersonalizedAds()
                ? PublisherPrivacyPersonalizationState.Disabled
                : PublisherPrivacyPersonalizationState.Default,
            PublisherFirstPartyIdEnabled = !cfg.disablePublisherFirstPartyId
        };

        if (cfg.testDeviceIds != null && cfg.testDeviceIds.Count > 0)
        {
            requestConfig.TestDeviceIds = new List<string>(cfg.testDeviceIds);
        }

        MobileAds.SetRequestConfiguration(requestConfig);
    }

    /// <summary>
    /// Hook for a future compliant neutral age gate (mixed-audience apps).
    /// Defaults to child-directed/non-personalized until explicitly confirmed otherwise.
    /// </summary>
    public void SetAgeRestrictedState(bool isChildOrUnknownAge)
    {
        _isChildOrUnknownAge = isChildOrUnknownAge || Config.enforceChildDirectedTreatment;
        ApplyChildSafetyConfiguration();
    }

    private bool ShouldRequestNonPersonalizedAds()
    {
        return _isChildOrUnknownAge || Config.disablePersonalizedAds;
    }

    private AdRequest BuildAdRequest()
    {
        var request = new AdRequest();
        if (ShouldRequestNonPersonalizedAds())
        {
            request.Extras["npa"] = "1";
        }
        return request;
    }

    private static MaxAdContentRating ToAdMobContentRating(AdContentRatingLevel level)
    {
        switch (level)
        {
            case AdContentRatingLevel.G: return MaxAdContentRating.G;
            case AdContentRatingLevel.PG: return MaxAdContentRating.PG;
            case AdContentRatingLevel.T: return MaxAdContentRating.T;
            case AdContentRatingLevel.MA: return MaxAdContentRating.MA;
            default: return MaxAdContentRating.G;
        }
    }

    private void LogValidationWarnings()
    {
        var warnings = Config.GetValidationWarnings();
        for (int i = 0; i < warnings.Count; i++)
        {
            Debug.LogWarning($"[AdMob][Config] {warnings[i]}");
        }
    }

    #endregion

    // ===================================================================
    #region Ad Unit ID Resolution
    // ===================================================================

    private bool HasConfiguredInterstitialId()
    {
        if (Config.ShouldUseTestAds()) return true;
        if (Application.platform == RuntimePlatform.IPhonePlayer)
        {
            string iosId = !string.IsNullOrWhiteSpace(Config.iosInterstitialId) ? Config.iosInterstitialId : interstitialIdIOS;
            if (!string.IsNullOrWhiteSpace(iosId)) return true;
            if (Config.allowSharedAdUnitIdsFallbackOnIOS)
                return !string.IsNullOrWhiteSpace(!string.IsNullOrWhiteSpace(Config.androidInterstitialId) ? Config.androidInterstitialId : interstitialId);
            return false;
        }
        return !string.IsNullOrWhiteSpace(!string.IsNullOrWhiteSpace(Config.androidInterstitialId) ? Config.androidInterstitialId : interstitialId);
    }

    public string GetBannerId()
    {
        if (Config.ShouldUseTestAds())
        {
            return Application.platform == RuntimePlatform.IPhonePlayer
                ? AdSystemConfig.TestIOSBannerId
                : AdSystemConfig.TestAndroidBannerId;
        }

        if (Application.platform == RuntimePlatform.IPhonePlayer)
        {
            string id = !string.IsNullOrWhiteSpace(Config.iosBannerId) ? Config.iosBannerId : bannerIdIOS;
            if (string.IsNullOrWhiteSpace(id))
            {
                if (Config.allowSharedAdUnitIdsFallbackOnIOS)
                    return !string.IsNullOrWhiteSpace(Config.androidBannerId) ? Config.androidBannerId : bannerId;
                if (!_missingBannerIdLogged)
                {
                    _missingBannerIdLogged = true;
                    Debug.LogError("[AdMob] iOS Banner Ad Unit ID is not configured. Provide a dedicated iOS ID or enable allowSharedAdUnitIdsFallbackOnIOS in AdSystemConfig.");
                }
            }
            return id ?? string.Empty;
        }

        return !string.IsNullOrWhiteSpace(Config.androidBannerId) ? Config.androidBannerId : bannerId;
    }

    public string GetInterstitialId()
    {
        if (Config.ShouldUseTestAds())
        {
            return Application.platform == RuntimePlatform.IPhonePlayer
                ? AdSystemConfig.TestIOSInterstitialId
                : AdSystemConfig.TestAndroidInterstitialId;
        }

        if (Application.platform == RuntimePlatform.IPhonePlayer)
        {
            string id = !string.IsNullOrWhiteSpace(Config.iosInterstitialId) ? Config.iosInterstitialId : interstitialIdIOS;
            if (string.IsNullOrWhiteSpace(id))
            {
                if (Config.allowSharedAdUnitIdsFallbackOnIOS)
                    return !string.IsNullOrWhiteSpace(Config.androidInterstitialId) ? Config.androidInterstitialId : interstitialId;
                if (!_missingInterstitialIdLogged)
                {
                    _missingInterstitialIdLogged = true;
                    Debug.LogError("[AdMob] iOS Interstitial Ad Unit ID is not configured. Provide a dedicated iOS ID or enable allowSharedAdUnitIdsFallbackOnIOS in AdSystemConfig.");
                }
            }
            return id ?? string.Empty;
        }

        return !string.IsNullOrWhiteSpace(Config.androidInterstitialId) ? Config.androidInterstitialId : interstitialId;
    }

    public string GetRewardedId()
    {
        if (Config.ShouldUseTestAds())
        {
            return Application.platform == RuntimePlatform.IPhonePlayer
                ? AdSystemConfig.TestIOSRewardedId
                : AdSystemConfig.TestAndroidRewardedId;
        }

        if (Application.platform == RuntimePlatform.IPhonePlayer)
        {
            string id = !string.IsNullOrWhiteSpace(Config.iosRewardedId) ? Config.iosRewardedId : rewardedIdIOS;
            if (string.IsNullOrWhiteSpace(id))
            {
                if (Config.allowSharedAdUnitIdsFallbackOnIOS)
                    return !string.IsNullOrWhiteSpace(Config.androidRewardedId) ? Config.androidRewardedId : rewardedId;
                if (!_missingRewardedIdLogged)
                {
                    _missingRewardedIdLogged = true;
                    Debug.LogError("[AdMob] iOS Rewarded Ad Unit ID is not configured. Provide a dedicated iOS ID or enable allowSharedAdUnitIdsFallbackOnIOS in AdSystemConfig.");
                }
            }
            return id ?? string.Empty;
        }

        return !string.IsNullOrWhiteSpace(Config.androidRewardedId) ? Config.androidRewardedId : rewardedId;
    }

    #endregion

    // ===================================================================
    #region Rewarded Ad Lifecycle & State Machine
    // ===================================================================

    public void LoadRewardedAd(Action<bool> onLoadedCallback = null)
    {
        if (!Config.enableRewardedAds)
        {
            onLoadedCallback?.Invoke(false);
            return;
        }

        if (_rewardedAdState == RewardedAdState.Showing || _isInterstitialShowing)
        {
            Debug.LogWarning("[AdMob] Cannot load a Rewarded Ad while a full-screen ad is showing.");
            onLoadedCallback?.Invoke(false);
            return;
        }

        if (!IsOnline)
        {
            LogVerbose("[AdMob] Offline: skipping Rewarded Ad load.");
            _rewardedAdState = RewardedAdState.Failed;
            onLoadedCallback?.Invoke(false);
            return;
        }

        if (!_isSdkInitialized)
        {
            if (!_isInitializingSdk) InitializeMobileAds();
            LogVerbose("[AdMob] SDK not ready yet for Rewarded Ad load.");
            onLoadedCallback?.Invoke(false);
            return;
        }

        string adUnitId = GetRewardedId();
        if (string.IsNullOrWhiteSpace(adUnitId))
        {
            _rewardedAdState = RewardedAdState.Failed;
            onLoadedCallback?.Invoke(false);
            return;
        }

        if (onLoadedCallback != null)
        {
            _pendingRewardedLoadCallbacks.Add(onLoadedCallback);
        }

        if (_isRewardedLoading)
        {
            LogVerbose("[AdMob] Rewarded Ad load already in progress; callback queued.");
            return;
        }

        if (_rewardedRetryCoroutine != null)
        {
            StopCoroutine(_rewardedRetryCoroutine);
            _rewardedRetryCoroutine = null;
        }

        DisposeRewardedAd();

        _isRewardedLoading = true;
        _rewardedAdState = RewardedAdState.Loading;
        LogVerbose($"[AdMob] Loading Rewarded Ad (Unit: {adUnitId}, TestMode: {IsUsingTestAds})...");

        AdRequest adRequest = BuildAdRequest();
        RewardedAd.Load(adUnitId, adRequest, (RewardedAd ad, LoadAdError error) =>
        {
            EnqueueMainThread(() =>
            {
                _isRewardedLoading = false;

                if (error != null || ad == null)
                {
                    _rewardedAdState = RewardedAdState.Failed;
                    _rewardedRetryCount++;
                    Debug.LogError($"[AdMob] Rewarded Ad failed to load (attempt {_rewardedRetryCount}): {error?.GetMessage()} (Code: {error?.GetCode()})");
                    InvokePendingRewardedLoadCallbacks(false);
                    ScheduleRewardedRetry();
                    return;
                }

                _rewardedRetryCount = 0;
                _rewardedAd = ad;
                _rewardedAdState = RewardedAdState.Ready;
                LogVerbose("[AdMob] Rewarded Ad loaded and ready.");

                RegisterRewardedAdEvents(_rewardedAd);
                InvokePendingRewardedLoadCallbacks(true);
            });
        });
    }

    private void InvokePendingRewardedLoadCallbacks(bool success)
    {
        if (_pendingRewardedLoadCallbacks.Count == 0) return;
        var callbacks = new List<Action<bool>>(_pendingRewardedLoadCallbacks);
        _pendingRewardedLoadCallbacks.Clear();

        for (int i = 0; i < callbacks.Count; i++)
        {
            callbacks[i]?.Invoke(success);
        }
    }

    private void RegisterRewardedAdEvents(RewardedAd ad)
    {
        if (ad == null) return;

        ad.OnAdFullScreenContentOpened += () =>
        {
            EnqueueMainThread(() =>
            {
                LogVerbose($"[AdMob] Rewarded Ad opened (Op: {_activeOperationId}).");
                _rewardedAdState = RewardedAdState.Showing;
                CaptureAndApplyAdPauseState();
                OnRewardedAdOpened?.Invoke();
            });
        };

        ad.OnAdFullScreenContentClosed += () =>
        {
            EnqueueMainThread(() =>
            {
                LogVerbose($"[AdMob] Rewarded Ad closed. RewardEarned={_currentRewardEarned} (Op: {_activeOperationId}).");
                _rewardedAdState = RewardedAdState.Closed;
                _hasClosedRewardedAdThisSession = true;
                _lastRewardedAdClosedTime = _sessionElapsedSeconds;

                RestoreAudioAndTimeScale();
                OnRewardedAdClosed?.Invoke();

                string opId = _activeOperationId;
                bool earned = _currentRewardEarned;

                DisposeRewardedAd();
                FinalizeRewardedAdOperation(opId, earned);

                if (Config.enableRewardedAds && IsOnline)
                {
                    ScheduleRewardedRetry(immediate: true);
                }
            });
        };

        ad.OnAdFullScreenContentFailed += (AdError error) =>
        {
            EnqueueMainThread(() =>
            {
                Debug.LogError($"[AdMob] Rewarded Ad failed to show: {error?.GetMessage()} (Code: {error?.GetCode()}) (Op: {_activeOperationId}).");
                _rewardedAdState = RewardedAdState.Failed;
                _rewardedRetryCount++;

                RestoreAudioAndTimeScale();
                OnRewardedAdClosed?.Invoke();

                string opId = _activeOperationId;

                DisposeRewardedAd();
                FinalizeRewardedAdOperation(opId, false);
                ScheduleRewardedRetry();
            });
        };

        ad.OnAdPaid += (AdValue adValue) =>
        {
            EnqueueMainThread(() =>
            {
                LogVerbose($"[AdMob] Rewarded Ad paid: {adValue.Value} {adValue.CurrencyCode} (Precision: {adValue.Precision})");
            });
        };

        ad.OnAdClicked += () =>
        {
            EnqueueMainThread(() => LogVerbose("[AdMob] Rewarded Ad clicked."));
        };

        ad.OnAdImpressionRecorded += () =>
        {
            EnqueueMainThread(() => LogVerbose("[AdMob] Rewarded Ad impression recorded."));
        };
    }

    /// <summary>
    /// Displays an optional player-initiated rewarded ad with strict single-grant idempotency.
    /// Always invokes onResult exactly once.
    /// </summary>
    public void ShowRewardedAd(Action<bool> onResult)
    {
        if (!Config.enableRewardedAds)
        {
            onResult?.Invoke(false);
            return;
        }

        if (_activeOperationId != null || _isInterstitialShowing)
        {
            Debug.LogWarning("[AdMob] Another full-screen ad operation is active. Returning false immediately.");
            onResult?.Invoke(false);
            return;
        }

        if (!IsOnline)
        {
            Debug.LogWarning("[AdMob] Cannot show Rewarded Ad while offline.");
            onResult?.Invoke(false);
            return;
        }

        string operationId = Guid.NewGuid().ToString("N");
        _activeOperationId = operationId;
        _currentRewardEarned = false;
        _rewardedOpFinalized = false;
        _pendingRewardedCallback = onResult;

        LogVerbose($"[AdMob] Starting Rewarded Ad operation: {operationId}");

        if (IsRewardedAdReady)
        {
            PresentLoadedRewardedAd(operationId);
        }
        else
        {
            LogVerbose("[AdMob] Rewarded Ad not ready. Attempting bounded on-demand load...");
            if (_activeWatchdogCoroutine != null) StopCoroutine(_activeWatchdogCoroutine);
            _activeWatchdogCoroutine = StartCoroutine(LoadAndShowRewardedWatchdog(operationId, Config.rewardedLoadTimeoutSeconds));
        }
    }

    private void PresentLoadedRewardedAd(string operationId)
    {
        if (_rewardedAd == null || !_rewardedAd.CanShowAd())
        {
            Debug.LogError($"[AdMob] Cannot present Rewarded Ad for {operationId}: ad unavailable.");
            FinalizeRewardedAdOperation(operationId, false);
            ScheduleRewardedRetry();
            return;
        }

        _rewardedAdState = RewardedAdState.Showing;
        _rewardedRetryCount = 0;

        if (_activeWatchdogCoroutine != null) StopCoroutine(_activeWatchdogCoroutine);
        _activeWatchdogCoroutine = StartCoroutine(ShowRewardedSafetyWatchdog(operationId, Config.rewardedShowSafetyTimeoutSeconds));

        LogVerbose($"[AdMob] Presenting Rewarded Ad (Op: {operationId})...");

        try
        {
            _rewardedAd.Show((Reward reward) =>
            {
                EnqueueMainThread(() =>
                {
                    if (_activeOperationId == operationId && !_rewardedOpFinalized && !_currentRewardEarned)
                    {
                        _currentRewardEarned = true;
                        LogVerbose($"[AdMob] Reward earned (once): {reward.Type} x{reward.Amount} (Op: {operationId})");
                    }
                });
            });
        }
        catch (Exception ex)
        {
            Debug.LogError($"[AdMob] Exception presenting Rewarded Ad: {ex.Message}");
            RestoreAudioAndTimeScale();
            OnRewardedAdClosed?.Invoke();
            DisposeRewardedAd();
            FinalizeRewardedAdOperation(operationId, false);
            ScheduleRewardedRetry();
        }
    }

    private IEnumerator LoadAndShowRewardedWatchdog(string operationId, float timeoutSeconds)
    {
        bool loadComplete = false;
        bool loadSucceeded = false;

        LoadRewardedAd(success =>
        {
            loadComplete = true;
            loadSucceeded = success;
        });

        float timer = 0f;
        while (!loadComplete && timer < timeoutSeconds)
        {
            timer += Time.unscaledDeltaTime;
            yield return null;
        }

        if (_activeOperationId != operationId) yield break;

        if (loadComplete && loadSucceeded && IsRewardedAdReady)
        {
            PresentLoadedRewardedAd(operationId);
        }
        else
        {
            Debug.LogWarning($"[AdMob] Rewarded Ad on-demand load failed or timed out after {timeoutSeconds:F0}s (Op: {operationId}).");
            FinalizeRewardedAdOperation(operationId, false);
        }
    }

    private IEnumerator ShowRewardedSafetyWatchdog(string operationId, float maxShowDuration)
    {
        yield return new WaitForSecondsRealtime(maxShowDuration);

        if (_activeOperationId == operationId && !_rewardedOpFinalized)
        {
            Debug.LogWarning($"[AdMob] Rewarded Ad show operation {operationId} exceeded safety timeout ({maxShowDuration:F0}s). Performing terminal cleanup.");
            RestoreAudioAndTimeScale();
            OnRewardedAdClosed?.Invoke();
            DisposeRewardedAd();
            FinalizeRewardedAdOperation(operationId, _currentRewardEarned);
            ScheduleRewardedRetry();
        }
    }

    private void FinalizeRewardedAdOperation(string operationId, bool rewardGranted)
    {
        if (string.IsNullOrEmpty(operationId) || _rewardedOpFinalized || _activeOperationId != operationId)
            return;

        _rewardedOpFinalized = true;
        LogVerbose($"[AdMob] Finalizing Rewarded Ad op {operationId}. RewardGranted={rewardGranted}");

        if (_activeWatchdogCoroutine != null)
        {
            StopCoroutine(_activeWatchdogCoroutine);
            _activeWatchdogCoroutine = null;
        }

        _activeOperationId = null;
        _currentRewardEarned = false;
        _rewardedAdState = RewardedAdState.Idle;

        var callback = _pendingRewardedCallback;
        _pendingRewardedCallback = null;

        callback?.Invoke(rewardGranted);
    }

    private void ScheduleRewardedRetry(bool immediate = false)
    {
        if (!Config.enableRewardedAds || !IsOnline) return;
        if (_rewardedRetryCoroutine != null || _isRewardedLoading || IsRewardedAdReady) return;
        if (!immediate && _rewardedRetryCount >= Config.maxConsecutiveLoadRetries)
        {
            LogVerbose($"[AdMob] Rewarded Ad retry limit reached ({_rewardedRetryCount}/{Config.maxConsecutiveLoadRetries}). Waiting for reconnect or user request.");
            return;
        }

        float delay = immediate ? 1f : AdFrequencyPolicy.ComputeRetryDelaySeconds(Config, _rewardedRetryCount);
        _rewardedRetryCoroutine = StartCoroutine(RetryRewardedAfterDelay(delay));
    }

    private IEnumerator RetryRewardedAfterDelay(float delay)
    {
        yield return new WaitForSecondsRealtime(delay);
        _rewardedRetryCoroutine = null;

        if (!_isRewardedLoading && !IsRewardedAdReady && _activeOperationId == null && IsOnline)
        {
            LoadRewardedAd();
        }
    }

    private void DisposeRewardedAd()
    {
        if (_rewardedAd != null)
        {
            _rewardedAd.Destroy();
            _rewardedAd = null;
        }
    }

    #endregion

    // ===================================================================
    #region Interstitial Ad (Frequency-Capped Natural Breaks)
    // ===================================================================

    /// <summary>
    /// Call when a single-player level is legitimately completed (Win).
    /// Prevents duplicate counting for the same level and triggers smart preloading when approaching eligibility.
    /// </summary>
    public void NotifyLevelCompleted(int displayLevel)
    {
        if (AreAdsRemoved || IsInMultiplayerContext) return;

        if (displayLevel > 0 && displayLevel == _lastCompletedDisplayLevel)
        {
            LogVerbose($"[AdMob] Ignoring duplicate completion notification for level {displayLevel}.");
            return;
        }
        _lastCompletedDisplayLevel = displayLevel;

        _levelsCompletedSinceLastInterstitial++;
        LogVerbose($"[AdMob] Level {displayLevel} completed | Levels={_levelsCompletedSinceLastInterstitial}/{Config.EffectiveMinLevelsCompletedBetweenInterstitials} | Session={_sessionElapsedSeconds:F1}s/{Config.EffectiveInitialSessionGraceSeconds:F1}s | Shown={_interstitialsShownThisSession}/{Config.EffectiveMaxInterstitialsPerSession} | InterstitialReady={IsInterstitialAdReady}");

        if (_isSdkInitialized && !_isInterstitialLoading && !IsInterstitialAdReady && IsOnline &&
            HasConfiguredInterstitialId() &&
            AdFrequencyPolicy.ShouldPreloadInterstitial(
                Config,
                AreAdsRemoved,
                IsInMultiplayerContext,
                _interstitialsShownThisSession,
                _levelsCompletedSinceLastInterstitial,
                _sessionElapsedSeconds))
        {
            LoadInterstitialAd();
        }
    }

    public bool CanShowInterstitialNow(out string reason, InterstitialBreakType breakType = InterstitialBreakType.LevelComplete)
    {
        bool gameplayActive = UIManager.Instance != null && UIManager.Instance.isgameactive() &&
                              breakType != InterstitialBreakType.LevelComplete;

        var input = new InterstitialEligibilityInput
        {
            AdsRemoved = AreAdsRemoved,
            IsGameplayActive = gameplayActive,
            IsMultiplayerContext = IsInMultiplayerContext,
            IsAnyFullScreenAdShowing = IsAnyFullScreenAdShowing || _activeOperationId != null,
            IsAdLoadedAndReady = IsInterstitialAdReady,
            IsOnline = IsOnline,
            BreakType = breakType,
            SessionElapsedSeconds = _sessionElapsedSeconds,
            HasShownInterstitialThisSession = _hasShownInterstitialThisSession,
            SecondsSinceLastInterstitial = _sessionElapsedSeconds - _lastInterstitialTime,
            HasClosedRewardedAdThisSession = _hasClosedRewardedAdThisSession,
            SecondsSinceLastRewardedAd = _sessionElapsedSeconds - _lastRewardedAdClosedTime,
            LevelsCompletedSinceLastInterstitial = _levelsCompletedSinceLastInterstitial,
            InterstitialsShownThisSession = _interstitialsShownThisSession
        };

        return AdFrequencyPolicy.CanShowInterstitial(Config, input, out reason);
    }

    /// <summary>
    /// Attempts to show an interstitial at a natural break (never blocks gameplay if ineligible or unavailable).
    /// Invokes onFinished immediately if no ad is shown, or exactly once after the ad closes/fails.
    /// </summary>
    public bool TryShowInterstitialAtNaturalBreak(InterstitialBreakType breakType, Action onFinished)
    {
        bool eligible = CanShowInterstitialNow(out string reason, breakType);
        string cooldownStatus = _hasShownInterstitialThisSession
            ? $"{(_sessionElapsedSeconds - _lastInterstitialTime):F1}s/{Config.EffectiveMinSecondsBetweenInterstitials:F1}s"
            : "N/A (none shown yet)";
        string rewardedCooldownStatus = _hasClosedRewardedAdThisSession
            ? $"{(_sessionElapsedSeconds - _lastRewardedAdClosedTime):F1}s/{Config.EffectiveCooldownAfterRewardedAdSeconds:F1}s"
            : "N/A";

        LogVerbose(
            $"[AdMob] Interstitial check ({breakType}) | Eligible={eligible} | Reason='{reason}' | " +
            $"Session={_sessionElapsedSeconds:F1}s/{Config.EffectiveInitialSessionGraceSeconds:F1}s | " +
            $"Levels={_levelsCompletedSinceLastInterstitial}/{Config.EffectiveMinLevelsCompletedBetweenInterstitials} | " +
            $"Cooldown={cooldownStatus} | RewardedCooldown={rewardedCooldownStatus} | " +
            $"Shown={_interstitialsShownThisSession}/{Config.EffectiveMaxInterstitialsPerSession} | " +
            $"Ready={IsInterstitialAdReady} | Loading={_isInterstitialLoading} | Online={IsOnline} | " +
            $"AdsRemoved={AreAdsRemoved} | Multiplayer={IsInMultiplayerContext} | TestFreq={Config.IsTemporaryTestFrequencyActive}");

        if (!eligible)
        {
            // If we only lacked a loaded ad (all caps passed), opportunistically preload for next break
            if (IsOnline && !AreAdsRemoved && !IsInMultiplayerContext &&
                breakType == InterstitialBreakType.LevelComplete &&
                !IsInterstitialAdReady && !_isInterstitialLoading &&
                HasConfiguredInterstitialId() &&
                _interstitialsShownThisSession < Config.EffectiveMaxInterstitialsPerSession &&
                _levelsCompletedSinceLastInterstitial >= Config.EffectiveMinLevelsCompletedBetweenInterstitials)
            {
                LoadInterstitialAd();
            }

            onFinished?.Invoke();
            return false;
        }

        _isInterstitialShowing = true;
        _interstitialOpenedRecorded = false;
        _interstitialRetryCount = 0;
        _pendingInterstitialClosedCallback = onFinished;

        if (_interstitialSafetyWatchdogCoroutine != null) StopCoroutine(_interstitialSafetyWatchdogCoroutine);
        _interstitialSafetyWatchdogCoroutine = StartCoroutine(InterstitialSafetyWatchdog(90f));

        LogVerbose($"[AdMob] Interstitial show requested ({breakType}) | Unit={GetInterstitialId()}...");

        try
        {
            _interstitialAd.Show();
            // Do NOT destroy or reload here! Destruction & reload occur strictly in Close/Fail callbacks.
            return true;
        }
        catch (Exception ex)
        {
            Debug.LogError($"[AdMob] Exception showing Interstitial Ad: {ex.Message}");
            CleanupInterstitialAfterDismiss(wasShown: false);
            return false;
        }
    }

    public bool TryShowInterstitialAtNaturalBreak(InterstitialBreakType breakType = InterstitialBreakType.LevelComplete)
    {
        return TryShowInterstitialAtNaturalBreak(breakType, null);
    }

    private void LoadInterstitialAd()
    {
        if (AreAdsRemoved || IsInMultiplayerContext || _isInterstitialShowing)
            return;

        if (_interstitialsShownThisSession >= Config.EffectiveMaxInterstitialsPerSession)
            return;

        if (!IsOnline)
        {
            LogVerbose("[AdMob] Offline: skipping Interstitial Ad load.");
            return;
        }

        if (!_isSdkInitialized)
        {
            if (!_isInitializingSdk) InitializeMobileAds();
            return;
        }

        if (_isInterstitialLoading)
        {
            LogVerbose("[AdMob] Interstitial load already in progress.");
            return;
        }

        string adUnitId = GetInterstitialId();
        if (string.IsNullOrWhiteSpace(adUnitId))
            return;

        if (_interstitialRetryCoroutine != null)
        {
            StopCoroutine(_interstitialRetryCoroutine);
            _interstitialRetryCoroutine = null;
        }

        DisposeInterstitialAd();

        _isInterstitialLoading = true;
        LogVerbose($"[AdMob] Loading Interstitial Ad (Unit: {adUnitId}, TestMode: {IsUsingTestAds})...");

        AdRequest adRequest = BuildAdRequest();
        InterstitialAd.Load(adUnitId, adRequest, (InterstitialAd ad, LoadAdError error) =>
        {
            EnqueueMainThread(() =>
            {
                _isInterstitialLoading = false;

                if (error != null || ad == null)
                {
                    _interstitialRetryCount++;
                    Debug.LogError($"[AdMob] Interstitial failed to load (attempt {_interstitialRetryCount}): {error?.GetMessage()} (Code: {error?.GetCode()})");
                    ScheduleInterstitialRetry();
                    return;
                }

                _interstitialRetryCount = 0;
                _interstitialAd = ad;
                RegisterInterstitialAdEvents(_interstitialAd);
                LogVerbose("[AdMob] Interstitial Ad loaded and ready.");
            });
        });
    }

    private void RegisterInterstitialAdEvents(InterstitialAd ad)
    {
        if (ad == null) return;

        ad.OnAdFullScreenContentOpened += () =>
        {
            EnqueueMainThread(() =>
            {
                LogVerbose("[AdMob] Interstitial Ad opened.");
                _isInterstitialShowing = true;
                RecordInterstitialShownIfNeeded();
                CaptureAndApplyAdPauseState();
                OnInterstitialAdOpened?.Invoke();
            });
        };

        ad.OnAdFullScreenContentClosed += () =>
        {
            EnqueueMainThread(() =>
            {
                LogVerbose("[AdMob] Interstitial Ad closed.");
                CleanupInterstitialAfterDismiss(wasShown: true);
            });
        };

        ad.OnAdFullScreenContentFailed += (AdError error) =>
        {
            EnqueueMainThread(() =>
            {
                Debug.LogError($"[AdMob] Interstitial Ad failed to show: {error?.GetMessage()} (Code: {error?.GetCode()})");
                _interstitialRetryCount++;
                CleanupInterstitialAfterDismiss(wasShown: false);
                ScheduleInterstitialRetry();
            });
        };

        ad.OnAdPaid += (AdValue adValue) =>
        {
            EnqueueMainThread(() =>
            {
                LogVerbose($"[AdMob] Interstitial Ad paid: {adValue.Value} {adValue.CurrencyCode} (Precision: {adValue.Precision})");
            });
        };

        ad.OnAdClicked += () =>
        {
            EnqueueMainThread(() => LogVerbose("[AdMob] Interstitial Ad clicked."));
        };

        ad.OnAdImpressionRecorded += () =>
        {
            EnqueueMainThread(() =>
            {
                LogVerbose("[AdMob] Interstitial Ad impression recorded.");
                RecordInterstitialShownIfNeeded();
            });
        };
    }

    private void RecordInterstitialShownIfNeeded()
    {
        if (_interstitialOpenedRecorded) return;
        _interstitialOpenedRecorded = true;
        _hasShownInterstitialThisSession = true;
        _lastInterstitialTime = _sessionElapsedSeconds;
        _levelsCompletedSinceLastInterstitial = 0;
        _interstitialsShownThisSession++;
        LogVerbose($"[AdMob] Interstitial count this session: {_interstitialsShownThisSession}/{Config.EffectiveMaxInterstitialsPerSession}");
    }

    private void CleanupInterstitialAfterDismiss(bool wasShown)
    {
        if (_interstitialSafetyWatchdogCoroutine != null)
        {
            StopCoroutine(_interstitialSafetyWatchdogCoroutine);
            _interstitialSafetyWatchdogCoroutine = null;
        }

        if (wasShown)
        {
            RecordInterstitialShownIfNeeded();
        }

        _isInterstitialShowing = false;
        _interstitialOpenedRecorded = false;
        RestoreAudioAndTimeScale();
        DisposeInterstitialAd();

        var callback = _pendingInterstitialClosedCallback;
        _pendingInterstitialClosedCallback = null;

        OnInterstitialAdClosed?.Invoke();
        callback?.Invoke();
    }

    private IEnumerator InterstitialSafetyWatchdog(float maxShowDuration)
    {
        yield return new WaitForSecondsRealtime(maxShowDuration);
        if (_isInterstitialShowing)
        {
            Debug.LogWarning($"[AdMob] Interstitial exceeded safety timeout ({maxShowDuration:F0}s). Performing cleanup.");
            CleanupInterstitialAfterDismiss(wasShown: _interstitialOpenedRecorded);
        }
    }

    private void ScheduleInterstitialRetry()
    {
        if (AreAdsRemoved || IsInMultiplayerContext || !IsOnline) return;
        if (_interstitialsShownThisSession >= Config.EffectiveMaxInterstitialsPerSession) return;
        if (_interstitialRetryCoroutine != null || _isInterstitialLoading || IsInterstitialAdReady) return;
        if (_interstitialRetryCount >= Config.maxConsecutiveLoadRetries)
        {
            LogVerbose($"[AdMob] Interstitial retry limit reached ({_interstitialRetryCount}/{Config.maxConsecutiveLoadRetries}).");
            return;
        }

        float delay = AdFrequencyPolicy.ComputeRetryDelaySeconds(Config, _interstitialRetryCount);
        _interstitialRetryCoroutine = StartCoroutine(RetryInterstitialAfterDelay(delay));
    }

    private IEnumerator RetryInterstitialAfterDelay(float delay)
    {
        yield return new WaitForSecondsRealtime(delay);
        _interstitialRetryCoroutine = null;

        if (!AreAdsRemoved && !IsInMultiplayerContext && !_isInterstitialLoading && !IsInterstitialAdReady && IsOnline)
        {
            if (AdFrequencyPolicy.ShouldPreloadInterstitial(
                Config,
                AreAdsRemoved,
                IsInMultiplayerContext,
                _interstitialsShownThisSession,
                _levelsCompletedSinceLastInterstitial,
                _sessionElapsedSeconds))
            {
                LoadInterstitialAd();
            }
        }
    }

    private void DisposeInterstitialAd()
    {
        if (_interstitialAd != null)
        {
            _interstitialAd.Destroy();
            _interstitialAd = null;
        }
    }

    /// <summary>
    /// Legacy method retained for backwards compatibility. Always enforces centralized frequency limits.
    /// </summary>
    public void ShowInterstitialNow()
    {
        TryShowInterstitialAtNaturalBreak(InterstitialBreakType.LevelComplete);
    }

    /// <summary>
    /// Legacy method retained for backwards compatibility. Forced timer-based interstitials are disabled.
    /// </summary>
    public void StartAutoInterstitial()
    {
        LogVerbose("[AdMob] Timer-based forced auto-interstitials are disabled; natural-break policy in AdSystemConfig is active.");
    }

    public void StopAutoInterstitial()
    {
        if (_interstitialRetryCoroutine != null)
        {
            StopCoroutine(_interstitialRetryCoroutine);
            _interstitialRetryCoroutine = null;
        }
        DisposeInterstitialAd();
        DisposeBannerAd();
    }

    public void SetAutoInterstitialInterval(float seconds)
    {
        autoInterstitialInterval = Mathf.Max(180f, seconds);
        if (Config != null)
        {
            Config.minSecondsBetweenInterstitials = Mathf.Max(180f, seconds);
        }
    }

    #endregion

    // ===================================================================
    #region Banner Ad (Disabled by Default)
    // ===================================================================

    private void LoadBannerAd()
    {
        if (!Config.enableBanners || AreAdsRemoved || IsInMultiplayerContext || !IsOnline)
            return;

        if (!_isSdkInitialized || _isBannerLoading)
            return;

        string adUnitId = GetBannerId();
        if (string.IsNullOrWhiteSpace(adUnitId))
            return;

        DisposeBannerAd();

        _isBannerLoading = true;
        LogVerbose($"[AdMob] Loading Banner Ad (Unit: {adUnitId})...");

        _bannerView = new BannerView(adUnitId, AdSize.Banner, AdPosition.Bottom);
        _bannerView.OnBannerAdLoaded += () =>
        {
            EnqueueMainThread(() =>
            {
                _isBannerLoading = false;
                LogVerbose("[AdMob] Banner Ad loaded.");
            });
        };
        _bannerView.OnBannerAdLoadFailed += (LoadAdError error) =>
        {
            EnqueueMainThread(() =>
            {
                _isBannerLoading = false;
                Debug.LogWarning($"[AdMob] Banner Ad failed to load: {error?.GetMessage()}");
            });
        };

        _bannerView.LoadAd(BuildAdRequest());
        _bannerView.Hide();
        _bannerVisible = false;
    }

    public void ShowBanner()
    {
        bool gameplayActive = UIManager.Instance != null && UIManager.Instance.isgameactive();
        if (!AdFrequencyPolicy.CanShowBanner(Config, AreAdsRemoved, gameplayActive, IsInMultiplayerContext, out string reason))
        {
            LogVerbose($"[AdMob] Banner hidden/skipped: {reason}");
            HideBanner();
            return;
        }

        if (_bannerView == null) LoadBannerAd();
        _bannerView?.Show();
        _bannerVisible = _bannerView != null;
    }

    public void HideBanner()
    {
        _bannerView?.Hide();
        _bannerVisible = false;
    }

    public void ToggleBanner()
    {
        if (_bannerVisible) HideBanner();
        else ShowBanner();
    }

    public bool IsBannerVisible() => _bannerVisible;

    private void DisposeBannerAd()
    {
        if (_bannerView != null)
        {
            _bannerView.Destroy();
            _bannerView = null;
        }
        _bannerVisible = false;
        _isBannerLoading = false;
    }

    #endregion

    // ===================================================================
    #region Helpers (Audio, TimeScale, Multiplayer, Threading, Cleanup)
    // ===================================================================

    private void CaptureAndApplyAdPauseState()
    {
        if (Config.muteAudioDuringFullScreenAds && !_hasCapturedAudioState)
        {
            _previousAudioListenerPause = AudioListener.pause;
            _hasCapturedAudioState = true;
            AudioListener.pause = true;
        }

        // Never freeze Time.timeScale during a multiplayer session
        if (Config.pauseTimeScaleDuringSinglePlayerAds && !IsInMultiplayerContext && !_hasCapturedTimeScale)
        {
            _previousTimeScale = Time.timeScale;
            _hasCapturedTimeScale = true;
            Time.timeScale = 0f;
        }
    }

    private void RestoreAudioAndTimeScale()
    {
        if (_hasCapturedAudioState)
        {
            AudioListener.pause = _previousAudioListenerPause;
            _hasCapturedAudioState = false;
        }

        if (_hasCapturedTimeScale)
        {
            Time.timeScale = _previousTimeScale;
            _hasCapturedTimeScale = false;
        }
    }

    private bool CheckIsInMultiplayerContext()
    {
        string sceneName = !string.IsNullOrEmpty(_activeSceneName)
            ? _activeSceneName
            : SceneManager.GetActiveScene().name;

        if (Config.IsRestrictedScene(sceneName))
            return true;

        var nm = NetworkManager.Singleton;
        if (nm != null && (nm.IsListening || nm.IsClient || nm.IsServer))
            return true;

        return false;
    }

    private void TryResumePreloadingIfNeeded()
    {
        if (!IsOnline) return;

        if (!_isSdkInitialized)
        {
            if (!_isInitializingSdk) InitializeMobileAds();
            return;
        }

        // Reset retry counters on foreground reconnect so offline recovery works smoothly
        if (_rewardedRetryCount >= Config.maxConsecutiveLoadRetries)
            _rewardedRetryCount = 0;
        if (_interstitialRetryCount >= Config.maxConsecutiveLoadRetries)
            _interstitialRetryCount = 0;

        if (Config.enableRewardedAds && !IsRewardedAdReady && !_isRewardedLoading && _activeOperationId == null)
        {
            LoadRewardedAd();
        }
    }

    private void StopAllRetryAndWatchdogCoroutines()
    {
        if (_activeWatchdogCoroutine != null)
        {
            StopCoroutine(_activeWatchdogCoroutine);
            _activeWatchdogCoroutine = null;
        }
        if (_rewardedRetryCoroutine != null)
        {
            StopCoroutine(_rewardedRetryCoroutine);
            _rewardedRetryCoroutine = null;
        }
        if (_interstitialRetryCoroutine != null)
        {
            StopCoroutine(_interstitialRetryCoroutine);
            _interstitialRetryCoroutine = null;
        }
        if (_interstitialSafetyWatchdogCoroutine != null)
        {
            StopCoroutine(_interstitialSafetyWatchdogCoroutine);
            _interstitialSafetyWatchdogCoroutine = null;
        }
    }

    private void EnqueueMainThread(Action action)
    {
        if (action == null) return;
        _mainThreadQueue.Enqueue(action);
    }

    private void DrainMainThreadQueue()
    {
        while (_mainThreadQueue.TryDequeue(out Action action))
        {
            try
            {
                action?.Invoke();
            }
            catch (Exception ex)
            {
                Debug.LogError($"[AdMob] Exception executing main-thread callback: {ex}");
            }
        }
    }

    private void LogVerbose(string message)
    {
        if (Config == null || Config.enableVerboseLogs)
        {
            Debug.Log(message);
        }
    }

    #endregion
}
