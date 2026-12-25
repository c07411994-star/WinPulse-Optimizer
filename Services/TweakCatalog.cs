using Microsoft.Win32;
using WinPulseOptimizer.Models;

namespace WinPulseOptimizer.Services;

public sealed class TweakCatalog
{
    public List<SystemTweak> CreateAllTweaks() =>
    [
        // ================= 隱私與去廣告（參考 WinUtil / Optimizer / Win11Debloat / Sophia Script） =================
        new SystemTweak
        {
            Id = "disable_telemetry",
            Title = "停用 Windows 診斷與遙測 (Telemetry)",
            Description = "將 Windows 診斷資料回傳降為最低層級，減少背景資料蒐集與頻寬消耗。",
            DetailNote = "設定 Policies\\DataCollection\\AllowTelemetry = 0。",
            Category = TweakCategory.Privacy,
            Risk = RiskLevel.Safe,
            IncludeInOneClick = true,
            RequiresAdmin = true,
            IsSelected = true,
            Operations =
            [
                new RegistryOperation
                {
                    Hive = RegistryHive.LocalMachine,
                    SubKeyPath = @"SOFTWARE\Policies\Microsoft\Windows\DataCollection",
                    ValueName = "AllowTelemetry",
                    ValueKind = RegistryValueKind.DWord,
                    AppliedValue = 0,
                    DeleteOnRevert = true
                },
                new RegistryOperation
                {
                    Hive = RegistryHive.LocalMachine,
                    SubKeyPath = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Policies\DataCollection",
                    ValueName = "AllowTelemetry",
                    ValueKind = RegistryValueKind.DWord,
                    AppliedValue = 0,
                    DefaultValue = 1
                }
            ]
        },
        new SystemTweak
        {
            Id = "disable_advertising_id",
            Title = "關閉個人化廣告識別碼 (Advertising ID)",
            Description = "防止應用程式使用您的專屬廣告識別碼追蹤跨 App 行為並推送精準廣告。",
            DetailNote = "設定 HKCU\\...\\AdvertisingInfo\\Enabled = 0。",
            Category = TweakCategory.Privacy,
            Risk = RiskLevel.Safe,
            IncludeInOneClick = true,
            RequiresAdmin = false,
            IsSelected = true,
            Operations =
            [
                new RegistryOperation
                {
                    Hive = RegistryHive.CurrentUser,
                    SubKeyPath = @"Software\Microsoft\Windows\CurrentVersion\AdvertisingInfo",
                    ValueName = "Enabled",
                    ValueKind = RegistryValueKind.DWord,
                    AppliedValue = 0,
                    DefaultValue = 1
                }
            ]
        },
        new SystemTweak
        {
            Id = "disable_tips_and_ads",
            Title = "關閉開始功能表、鎖定畫面與設定頁推薦廣告",
            Description = "移除 Windows 提示通知、鎖定畫面焦點廣告與「開始」中的推廣建議。",
            DetailNote = "停用 ContentDeliveryManager 多項推薦與推廣開關。",
            Category = TweakCategory.Privacy,
            Risk = RiskLevel.Safe,
            IncludeInOneClick = true,
            RequiresAdmin = false,
            IsSelected = true,
            Operations =
            [
                new RegistryOperation
                {
                    Hive = RegistryHive.CurrentUser,
                    SubKeyPath = @"Software\Microsoft\Windows\CurrentVersion\ContentDeliveryManager",
                    ValueName = "SubscribedContent-338389Enabled",
                    ValueKind = RegistryValueKind.DWord,
                    AppliedValue = 0,
                    DefaultValue = 1
                },
                new RegistryOperation
                {
                    Hive = RegistryHive.CurrentUser,
                    SubKeyPath = @"Software\Microsoft\Windows\CurrentVersion\ContentDeliveryManager",
                    ValueName = "SubscribedContent-338393Enabled",
                    ValueKind = RegistryValueKind.DWord,
                    AppliedValue = 0,
                    DefaultValue = 1
                },
                new RegistryOperation
                {
                    Hive = RegistryHive.CurrentUser,
                    SubKeyPath = @"Software\Microsoft\Windows\CurrentVersion\ContentDeliveryManager",
                    ValueName = "SubscribedContent-353694Enabled",
                    ValueKind = RegistryValueKind.DWord,
                    AppliedValue = 0,
                    DefaultValue = 1
                },
                new RegistryOperation
                {
                    Hive = RegistryHive.CurrentUser,
                    SubKeyPath = @"Software\Microsoft\Windows\CurrentVersion\ContentDeliveryManager",
                    ValueName = "SubscribedContent-353696Enabled",
                    ValueKind = RegistryValueKind.DWord,
                    AppliedValue = 0,
                    DefaultValue = 1
                },
                new RegistryOperation
                {
                    Hive = RegistryHive.CurrentUser,
                    SubKeyPath = @"Software\Microsoft\Windows\CurrentVersion\ContentDeliveryManager",
                    ValueName = "SystemPaneSuggestionsEnabled",
                    ValueKind = RegistryValueKind.DWord,
                    AppliedValue = 0,
                    DefaultValue = 1
                },
                new RegistryOperation
                {
                    Hive = RegistryHive.CurrentUser,
                    SubKeyPath = @"Software\Microsoft\Windows\CurrentVersion\ContentDeliveryManager",
                    ValueName = "SoftLandingEnabled",
                    ValueKind = RegistryValueKind.DWord,
                    AppliedValue = 0,
                    DefaultValue = 1
                },
                new RegistryOperation
                {
                    Hive = RegistryHive.CurrentUser,
                    SubKeyPath = @"Software\Microsoft\Windows\CurrentVersion\ContentDeliveryManager",
                    ValueName = "RotatingLockScreenOverlayEnabled",
                    ValueKind = RegistryValueKind.DWord,
                    AppliedValue = 0,
                    DefaultValue = 1
                }
            ]
        },
        new SystemTweak
        {
            Id = "disable_bing_search",
            Title = "關閉開始功能表 Bing 網頁搜尋與搜尋亮點",
            Description = "讓 Windows 搜尋只找本機檔案與程式，速度明顯變快且不再跳出網頁推薦。",
            DetailNote = "停用 DisableSearchBoxSuggestions 與 BingSearchEnabled。",
            Category = TweakCategory.Privacy,
            Risk = RiskLevel.Safe,
            IncludeInOneClick = true,
            RequiresAdmin = false,
            RequiresExplorerRestart = true,
            IsSelected = true,
            Operations =
            [
                new RegistryOperation
                {
                    Hive = RegistryHive.CurrentUser,
                    SubKeyPath = @"Software\Policies\Microsoft\Windows\Explorer",
                    ValueName = "DisableSearchBoxSuggestions",
                    ValueKind = RegistryValueKind.DWord,
                    AppliedValue = 1,
                    DeleteOnRevert = true
                },
                new RegistryOperation
                {
                    Hive = RegistryHive.CurrentUser,
                    SubKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Search",
                    ValueName = "BingSearchEnabled",
                    ValueKind = RegistryValueKind.DWord,
                    AppliedValue = 0,
                    DefaultValue = 1
                },
                new RegistryOperation
                {
                    Hive = RegistryHive.CurrentUser,
                    SubKeyPath = @"Software\Microsoft\Windows\CurrentVersion\SearchSettings",
                    ValueName = "IsDynamicSearchBoxEnabled",
                    ValueKind = RegistryValueKind.DWord,
                    AppliedValue = 0,
                    DefaultValue = 1
                }
            ]
        },
        new SystemTweak
        {
            Id = "disable_consumer_features",
            Title = "阻止系統自動靜默安裝推廣 App",
            Description = "禁止 Windows 在更新後悄悄安裝 TikTok、Candy Crush 等第三方推廣軟體。",
            DetailNote = "設定 Policies\\CloudContent\\DisableWindowsConsumerFeatures = 1。",
            Category = TweakCategory.Privacy,
            Risk = RiskLevel.Safe,
            IncludeInOneClick = true,
            RequiresAdmin = true,
            IsSelected = true,
            Operations =
            [
                new RegistryOperation
                {
                    Hive = RegistryHive.LocalMachine,
                    SubKeyPath = @"SOFTWARE\Policies\Microsoft\Windows\CloudContent",
                    ValueName = "DisableWindowsConsumerFeatures",
                    ValueKind = RegistryValueKind.DWord,
                    AppliedValue = 1,
                    DeleteOnRevert = true
                }
            ]
        },
        new SystemTweak
        {
            Id = "disable_activity_history",
            Title = "停用活動歷程記錄與雲端上傳",
            Description = "停止記錄與上傳您開啟過的程式與檔案歷程至微軟帳號雲端。",
            DetailNote = "停用 Policies\\System 下的 ActivityFeed 與 PublishUserActivities。",
            Category = TweakCategory.Privacy,
            Risk = RiskLevel.Safe,
            IncludeInOneClick = true,
            RequiresAdmin = true,
            IsSelected = true,
            Operations =
            [
                new RegistryOperation
                {
                    Hive = RegistryHive.LocalMachine,
                    SubKeyPath = @"SOFTWARE\Policies\Microsoft\Windows\System",
                    ValueName = "EnableActivityFeed",
                    ValueKind = RegistryValueKind.DWord,
                    AppliedValue = 0,
                    DeleteOnRevert = true
                },
                new RegistryOperation
                {
                    Hive = RegistryHive.LocalMachine,
                    SubKeyPath = @"SOFTWARE\Policies\Microsoft\Windows\System",
                    ValueName = "PublishUserActivities",
                    ValueKind = RegistryValueKind.DWord,
                    AppliedValue = 0,
                    DeleteOnRevert = true
                },
                new RegistryOperation
                {
                    Hive = RegistryHive.LocalMachine,
                    SubKeyPath = @"SOFTWARE\Policies\Microsoft\Windows\System",
                    ValueName = "UploadUserActivities",
                    ValueKind = RegistryValueKind.DWord,
                    AppliedValue = 0,
                    DeleteOnRevert = true
                }
            ]
        },
        new SystemTweak
        {
            Id = "disable_feedback_prompts",
            Title = "停用微軟意見回饋彈窗與雲端剪貼簿同步",
            Description = "不再跳出「您願意推薦 Windows 嗎？」詢問視窗，並關閉跨裝置剪貼簿同步。",
            DetailNote = "設定 Siuf\\Rules\\NumberOfSIUFInPeriod = 0 與 Policies\\System\\AllowCrossDeviceClipboard = 0。",
            Category = TweakCategory.Privacy,
            Risk = RiskLevel.Safe,
            IncludeInOneClick = true,
            RequiresAdmin = true,
            IsSelected = true,
            Operations =
            [
                new RegistryOperation
                {
                    Hive = RegistryHive.CurrentUser,
                    SubKeyPath = @"Software\Microsoft\Siuf\Rules",
                    ValueName = "NumberOfSIUFInPeriod",
                    ValueKind = RegistryValueKind.DWord,
                    AppliedValue = 0,
                    DeleteOnRevert = true
                },
                new RegistryOperation
                {
                    Hive = RegistryHive.LocalMachine,
                    SubKeyPath = @"SOFTWARE\Policies\Microsoft\Windows\System",
                    ValueName = "AllowCrossDeviceClipboard",
                    ValueKind = RegistryValueKind.DWord,
                    AppliedValue = 0,
                    DeleteOnRevert = true
                }
            ]
        },
        new SystemTweak
        {
            Id = "disable_copilot",
            Title = "停用 Windows Copilot（群組原則層級）",
            Description = "從工作列與系統政策停用內建 Windows Copilot 側邊欄（不影響網頁版 AI）。",
            DetailNote = "設定 WindowsCopilot\\TurnOffWindowsCopilot = 1。",
            Category = TweakCategory.Privacy,
            Risk = RiskLevel.Recommended,
            IncludeInOneClick = false,
            RequiresAdmin = true,
            IsSelected = false,
            Operations =
            [
                new RegistryOperation
                {
                    Hive = RegistryHive.CurrentUser,
                    SubKeyPath = @"Software\Policies\Microsoft\Windows\WindowsCopilot",
                    ValueName = "TurnOffWindowsCopilot",
                    ValueKind = RegistryValueKind.DWord,
                    AppliedValue = 1,
                    DeleteOnRevert = true
                },
                new RegistryOperation
                {
                    Hive = RegistryHive.LocalMachine,
                    SubKeyPath = @"SOFTWARE\Policies\Microsoft\Windows\WindowsCopilot",
                    ValueName = "TurnOffWindowsCopilot",
                    ValueKind = RegistryValueKind.DWord,
                    AppliedValue = 1,
                    DeleteOnRevert = true
                }
            ]
        },
        new SystemTweak
        {
            Id = "disable_widgets",
            Title = "關閉工作列小工具 (Widgets) 與新聞推播",
            Description = "關閉左下角天氣與新聞小工具的常駐背景程序，節省記憶體並減少干擾。",
            DetailNote = "設定 Policies\\Microsoft\\Dsh\\AllowNewsAndInterests = 0。",
            Category = TweakCategory.Privacy,
            Risk = RiskLevel.Recommended,
            IncludeInOneClick = false,
            RequiresAdmin = true,
            RequiresExplorerRestart = true,
            IsSelected = false,
            Operations =
            [
                new RegistryOperation
                {
                    Hive = RegistryHive.LocalMachine,
                    SubKeyPath = @"SOFTWARE\Policies\Microsoft\Dsh",
                    ValueName = "AllowNewsAndInterests",
                    ValueKind = RegistryValueKind.DWord,
                    AppliedValue = 0,
                    DeleteOnRevert = true
                }
            ]
        },
        new SystemTweak
        {
            Id = "show_file_extensions",
            Title = "顯示已知檔案副檔名（防偽裝惡意檔）",
            Description = "在檔案總管一律顯示 .exe、.pdf、.docx 等副檔名，提高安全性與工作效率。",
            DetailNote = "設定 Explorer\\Advanced\\HideFileExt = 0。",
            Category = TweakCategory.Privacy,
            Risk = RiskLevel.Recommended,
            IncludeInOneClick = false,
            RequiresAdmin = false,
            RequiresExplorerRestart = true,
            IsSelected = false,
            Operations =
            [
                new RegistryOperation
                {
                    Hive = RegistryHive.CurrentUser,
                    SubKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Explorer\Advanced",
                    ValueName = "HideFileExt",
                    ValueKind = RegistryValueKind.DWord,
                    AppliedValue = 0,
                    DefaultValue = 1
                }
            ]
        },
        new SystemTweak
        {
            Id = "classic_context_menu",
            Title = "還原 Windows 10 經典完整右鍵選單（Win11 專用）",
            Description = "點擊右鍵直接顯示完整選單，免去每次多按一次「顯示其他選項」。",
            DetailNote = "建立 CLSID {86ca1aa0-34aa-4e8b-a509-50c905bae2a2}\\InprocServer32，需重啟檔案總管生效。",
            Category = TweakCategory.Privacy,
            Risk = RiskLevel.Advanced,
            IncludeInOneClick = false,
            RequiresAdmin = false,
            RequiresExplorerRestart = true,
            IsSelected = false,
            Operations =
            [
                new RegistryOperation
                {
                    Hive = RegistryHive.CurrentUser,
                    SubKeyPath = @"Software\Classes\CLSID\{86ca1aa0-34aa-4e8b-a509-50c905bae2a2}\InprocServer32",
                    ValueName = "",
                    ValueKind = RegistryValueKind.String,
                    AppliedValue = "",
                    DeleteOnRevert = true,
                    CreateEmptyKeyOnly = true
                }
            ]
        },

        // ================= 效能與遊戲加速 =================
        new SystemTweak
        {
            Id = "enable_game_mode",
            Title = "啟用 Windows 遊戲模式 (Game Mode)",
            Description = "執行遊戲或高效能程式時，系統優先分配 CPU/GPU 資源並暫緩背景更新通知。",
            DetailNote = "設定 GameBar\\AutoGameModeEnabled = 1。",
            Category = TweakCategory.Performance,
            Risk = RiskLevel.Safe,
            IncludeInOneClick = true,
            RequiresAdmin = false,
            IsSelected = true,
            Operations =
            [
                new RegistryOperation
                {
                    Hive = RegistryHive.CurrentUser,
                    SubKeyPath = @"Software\Microsoft\GameBar",
                    ValueName = "AllowAutoGameMode",
                    ValueKind = RegistryValueKind.DWord,
                    AppliedValue = 1,
                    DefaultValue = 1
                },
                new RegistryOperation
                {
                    Hive = RegistryHive.CurrentUser,
                    SubKeyPath = @"Software\Microsoft\GameBar",
                    ValueName = "AutoGameModeEnabled",
                    ValueKind = RegistryValueKind.DWord,
                    AppliedValue = 1,
                    DefaultValue = 1
                }
            ]
        },
        new SystemTweak
        {
            Id = "disable_game_dvr",
            Title = "關閉 Xbox Game DVR 背景自動錄影",
            Description = "防止系統在背景持續錄製遊戲畫面，可顯著改善掉幀、微卡頓與輸入延遲。",
            DetailNote = "關閉 GameConfigStore\\GameDVR_Enabled 與 Policies\\GameDVR。",
            Category = TweakCategory.Performance,
            Risk = RiskLevel.Safe,
            IncludeInOneClick = true,
            RequiresAdmin = true,
            IsSelected = true,
            Operations =
            [
                new RegistryOperation
                {
                    Hive = RegistryHive.CurrentUser,
                    SubKeyPath = @"System\GameConfigStore",
                    ValueName = "GameDVR_Enabled",
                    ValueKind = RegistryValueKind.DWord,
                    AppliedValue = 0,
                    DefaultValue = 1
                },
                new RegistryOperation
                {
                    Hive = RegistryHive.LocalMachine,
                    SubKeyPath = @"SOFTWARE\Policies\Microsoft\Windows\GameDVR",
                    ValueName = "AllowGameDVR",
                    ValueKind = RegistryValueKind.DWord,
                    AppliedValue = 0,
                    DeleteOnRevert = true
                }
            ]
        },
        new SystemTweak
        {
            Id = "disable_delivery_optimization",
            Title = "關閉 Windows Update P2P 頻寬共享 (傳遞最佳化)",
            Description = "阻止電腦在背景將更新檔上傳分享給其他網路電腦，降低網路延遲與磁碟讀寫。",
            DetailNote = "設定 DeliveryOptimization\\DODownloadMode = 0（僅純 HTTP 下載）。",
            Category = TweakCategory.Performance,
            Risk = RiskLevel.Safe,
            IncludeInOneClick = true,
            RequiresAdmin = true,
            IsSelected = true,
            Operations =
            [
                new RegistryOperation
                {
                    Hive = RegistryHive.LocalMachine,
                    SubKeyPath = @"SOFTWARE\Policies\Microsoft\Windows\DeliveryOptimization",
                    ValueName = "DODownloadMode",
                    ValueKind = RegistryValueKind.DWord,
                    AppliedValue = 0,
                    DeleteOnRevert = true
                }
            ]
        },
        new SystemTweak
        {
            Id = "fast_menu_response",
            Title = "加快選單與視窗彈出反應速度",
            Description = "將系統選單延遲時間由預設 400ms 縮短至 80ms，操作體感更俐落跟手。",
            DetailNote = "設定 Control Panel\\Desktop\\MenuShowDelay = 80。",
            Category = TweakCategory.Performance,
            Risk = RiskLevel.Safe,
            IncludeInOneClick = true,
            RequiresAdmin = false,
            IsSelected = true,
            Operations =
            [
                new RegistryOperation
                {
                    Hive = RegistryHive.CurrentUser,
                    SubKeyPath = @"Control Panel\Desktop",
                    ValueName = "MenuShowDelay",
                    ValueKind = RegistryValueKind.String,
                    AppliedValue = "80",
                    DefaultValue = "400"
                }
            ]
        },
        new SystemTweak
        {
            Id = "disable_background_uwp_apps",
            Title = "限制商店 UWP App 在背景常駐執行",
            Description = "減少不必要的內建商店程式在背景佔用 RAM 與喚醒 CPU（不影響一般桌面軟體）。",
            DetailNote = "設定 BackgroundAccessApplications\\GlobalUserDisabled = 1。",
            Category = TweakCategory.Performance,
            Risk = RiskLevel.Safe,
            IncludeInOneClick = true,
            RequiresAdmin = false,
            IsSelected = true,
            Operations =
            [
                new RegistryOperation
                {
                    Hive = RegistryHive.CurrentUser,
                    SubKeyPath = @"Software\Microsoft\Windows\CurrentVersion\BackgroundAccessApplications",
                    ValueName = "GlobalUserDisabled",
                    ValueKind = RegistryValueKind.DWord,
                    AppliedValue = 1,
                    DefaultValue = 0
                }
            ]
        },
        new SystemTweak
        {
            Id = "disable_mouse_acceleration",
            Title = "停用滑鼠指標加速（1:1 精準移動）",
            Description = "關閉 Windows「增強指標精確度」，讓 FPS 遊戲與繪圖游標移動距離完全線性。",
            DetailNote = "設定 Control Panel\\Mouse\\MouseSpeed = 0。",
            Category = TweakCategory.Performance,
            Risk = RiskLevel.Recommended,
            IncludeInOneClick = false,
            RequiresAdmin = false,
            IsSelected = false,
            Operations =
            [
                new RegistryOperation
                {
                    Hive = RegistryHive.CurrentUser,
                    SubKeyPath = @"Control Panel\Mouse",
                    ValueName = "MouseSpeed",
                    ValueKind = RegistryValueKind.String,
                    AppliedValue = "0",
                    DefaultValue = "1"
                },
                new RegistryOperation
                {
                    Hive = RegistryHive.CurrentUser,
                    SubKeyPath = @"Control Panel\Mouse",
                    ValueName = "MouseThreshold1",
                    ValueKind = RegistryValueKind.String,
                    AppliedValue = "0",
                    DefaultValue = "6"
                },
                new RegistryOperation
                {
                    Hive = RegistryHive.CurrentUser,
                    SubKeyPath = @"Control Panel\Mouse",
                    ValueName = "MouseThreshold2",
                    ValueKind = RegistryValueKind.String,
                    AppliedValue = "0",
                    DefaultValue = "10"
                }
            ]
        },
        new SystemTweak
        {
            Id = "enable_hags",
            Title = "啟用硬體加速 GPU 排程 (HAGS)",
            Description = "讓現代獨立顯示卡（NVIDIA RTX / AMD RX）直接管理視訊記憶體排程，降低延遲。",
            DetailNote = "設定 GraphicsDrivers\\HwSchMode = 2（套用後需重新開機）。",
            Category = TweakCategory.Performance,
            Risk = RiskLevel.Advanced,
            IncludeInOneClick = false,
            RequiresAdmin = true,
            RequiresRestart = true,
            IsSelected = false,
            Operations =
            [
                new RegistryOperation
                {
                    Hive = RegistryHive.LocalMachine,
                    SubKeyPath = @"SYSTEM\CurrentControlSet\Control\GraphicsDrivers",
                    ValueName = "HwSchMode",
                    ValueKind = RegistryValueKind.DWord,
                    AppliedValue = 2,
                    DefaultValue = 1
                }
            ]
        },
        new SystemTweak
        {
            Id = "disable_hibernation",
            Title = "關閉系統休眠並移除 hiberfil.sys（桌機推薦）",
            Description = "釋放 C 槽 4 GB ~ 16 GB 空間並減少 SSD 寫入（若為筆電且習慣休眠請勿勾選）。",
            DetailNote = "執行 powercfg /h off（還原時執行 powercfg /h on）。",
            Category = TweakCategory.Performance,
            Risk = RiskLevel.Advanced,
            IncludeInOneClick = false,
            RequiresAdmin = true,
            CustomActionId = "hibernation",
            IsSelected = false
        }
    ];

    public bool LastApplyNeedsRestart { get; private set; }
    public bool LastApplyNeedsExplorerRestart { get; private set; }
    public bool LastRevertNeedsRestart { get; private set; }
    public bool LastRevertNeedsExplorerRestart { get; private set; }

    public static RegistryKey OpenBaseKey(RegistryHive hive) =>
        RegistryKey.OpenBaseKey(hive, Environment.Is64BitOperatingSystem ? RegistryView.Registry64 : RegistryView.Registry32);

    public static bool IsHibernationEnabled()
    {
        try
        {
            using var baseKey = OpenBaseKey(RegistryHive.LocalMachine);
            using var powerKey = baseKey.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\Power", writable: false);
            if (powerKey?.GetValue("HibernateEnabled") is int enabled)
                return enabled != 0;
        }
        catch
        {
            // fallback to hiberfil.sys check
        }

        var sysRoot = System.IO.Path.GetPathRoot(Environment.SystemDirectory) ?? @"C:\";
        return System.IO.File.Exists(System.IO.Path.Combine(sysRoot, "hiberfil.sys"));
    }

    public static bool IsTweakApplied(SystemTweak tweak)
    {
        if (tweak.CustomActionId == "hibernation")
            return !IsHibernationEnabled();

        if (tweak.Operations.Count == 0)
            return false;

        foreach (var op in tweak.Operations)
        {
            if (!IsOperationApplied(op))
                return false;
        }
        return true;
    }

    public void RefreshStatus(IEnumerable<SystemTweak> tweaks)
    {
        foreach (var tweak in tweaks)
        {
            tweak.IsCurrentlyApplied = IsTweakApplied(tweak);
        }
    }

    private static bool IsOperationApplied(RegistryOperation op)
    {
        try
        {
            using var baseKey = OpenBaseKey(op.Hive);
            using var subKey = baseKey.OpenSubKey(op.SubKeyPath, writable: false);
            if (subKey is null)
                return false;

            if (op.CreateEmptyKeyOnly)
            {
                var defVal = subKey.GetValue("", null, RegistryValueOptions.DoNotExpandEnvironmentNames);
                return defVal is string s && s.Length == 0;
            }

            var current = subKey.GetValue(op.ValueName, null, RegistryValueOptions.DoNotExpandEnvironmentNames);
            if (current is null)
                return false;

            return string.Equals(current.ToString(), op.AppliedValue.ToString(), StringComparison.OrdinalIgnoreCase);
        }
        catch
        {
            return false;
        }
    }

    private static bool TrySaveSnapshot(BackupService backupService, BackupSnapshot snapshot, string title, Action<string>? log)
    {
        try
        {
            backupService.SaveSnapshot(snapshot);
            return true;
        }
        catch (Exception ex)
        {
            log?.Invoke($"[略過] 無法寫入備份快照，為確保可還原已略過「{title}」：{ex.Message}");
            return false;
        }
    }

    public async Task<(int Applied, int Skipped)> ApplyTweaksAsync(
        IEnumerable<SystemTweak> tweaks,
        BackupService backupService,
        string snapshotDescription,
        bool dryRun,
        Action<string>? log = null)
    {
        LastApplyNeedsRestart = false;
        LastApplyNeedsExplorerRestart = false;

        var list = tweaks.ToList();
        if (list.Count == 0) return (0, 0);

        var snapshot = new BackupSnapshot
        {
            Id = DateTime.Now.ToString("yyyyMMdd_HHmmss"),
            CreatedAt = DateTime.Now,
            Description = snapshotDescription
        };

        int applied = 0;
        int skipped = 0;

        foreach (var tweak in list)
        {
            // Skip tweaks that are already applied so re-running never overwrites backups with already-optimized state
            if (IsTweakApplied(tweak))
            {
                log?.Invoke($"[已套用] 「{tweak.Title}」已處於最佳狀態，略過重複寫入。");
                skipped++;
                continue;
            }

            if (tweak.RequiresAdmin && !ProcessRunner.IsAdministrator() && !dryRun)
            {
                log?.Invoke($"[略過] 「{tweak.Title}」需要系統管理員權限，請點擊左下角提權按鈕。");
                skipped++;
                continue;
            }

            if (tweak.CustomActionId == "hibernation")
            {
                if (dryRun)
                {
                    log?.Invoke($"[模擬預覽] 將執行 powercfg /h off（{tweak.Title}）");
                    applied++;
                }
                else
                {
                    snapshot.PreviousHibernateEnabled = IsHibernationEnabled();
                    if (!TrySaveSnapshot(backupService, snapshot, tweak.Title, log))
                    {
                        snapshot.PreviousHibernateEnabled = null;
                        skipped++;
                        continue;
                    }

                    var res = await ProcessRunner.RunAsync("powercfg.exe", "/h off");
                    if (res.Success && !IsHibernationEnabled())
                    {
                        log?.Invoke("[完成] 已停用系統休眠並移除 hiberfil.sys。");
                        applied++;
                    }
                    else
                    {
                        log?.Invoke($"[失敗] 停用休眠失敗（系統狀態仍為啟用）：{res.StdErr} {res.StdOut}".Trim());
                        skipped++;
                    }
                }
                continue;
            }

            if (dryRun)
            {
                log?.Invoke($"[模擬預覽] 將套用「{tweak.Title}」（{tweak.Operations.Count} 項登錄檔設定）");
                applied++;
                continue;
            }

            try
            {
                var capturedEntries = new List<BackupRegistryEntry>(tweak.Operations.Count);
                bool anyCaptureFailed = false;
                foreach (var op in tweak.Operations)
                {
                    var entry = BackupService.CaptureRegistryEntry(op.Hive, op.SubKeyPath, op.ValueName);
                    if (entry.CaptureFailed)
                    {
                        anyCaptureFailed = true;
                        break;
                    }
                    capturedEntries.Add(entry);
                }

                if (anyCaptureFailed)
                {
                    log?.Invoke($"[略過] 無法安全備份「{tweak.Title}」原始登錄檔狀態，為確保可還原已略過套用。");
                    skipped++;
                    continue;
                }

                // 先落盤備份再寫入登錄檔：即使中途當機或斷電，已變更的項目仍有快照可還原
                int entriesBefore = snapshot.RegistryEntries.Count;
                snapshot.RegistryEntries.AddRange(capturedEntries);
                if (!TrySaveSnapshot(backupService, snapshot, tweak.Title, log))
                {
                    snapshot.RegistryEntries.RemoveRange(entriesBefore, capturedEntries.Count);
                    skipped++;
                    continue;
                }

                foreach (var op in tweak.Operations)
                {
                    using var baseKey = OpenBaseKey(op.Hive);
                    using var subKey = baseKey.CreateSubKey(op.SubKeyPath, writable: true);
                    if (subKey is null)
                        throw new InvalidOperationException($"無法建立登錄機碼：{op.SubKeyPath}");

                    subKey.SetValue(op.ValueName, op.AppliedValue, op.ValueKind);
                }

                if (!IsTweakApplied(tweak))
                    throw new InvalidOperationException("寫入後重新讀取的值不符，可能受群組原則或防護軟體管控。");

                if (tweak.RequiresRestart) LastApplyNeedsRestart = true;
                if (tweak.RequiresExplorerRestart) LastApplyNeedsExplorerRestart = true;

                log?.Invoke($"[完成] 已套用：{tweak.Title}");
                applied++;
            }
            catch (Exception ex)
            {
                log?.Invoke($"[失敗] 套用「{tweak.Title}」發生錯誤：{ex.Message}");
                skipped++;
            }
        }

        if (!dryRun && (snapshot.RegistryEntries.Count > 0 || snapshot.PreviousHibernateEnabled.HasValue))
            log?.Invoke($"[安全備份] 已自動儲存登錄檔備份快照：{System.IO.Path.GetFileName(snapshot.FilePath)}");

        if (!dryRun)
        {
            if (LastApplyNeedsRestart)
                log?.Invoke("[提示] 部分已套用的進階設定（如 HAGS）需重新開機後才會完全生效。");
            else if (LastApplyNeedsExplorerRestart)
                log?.Invoke("[提示] 部分介面／右鍵選單設定需重新啟動檔案總管（Explorer）後立即生效。");
        }

        RefreshStatus(list);
        return (applied, skipped);
    }

    public async Task<int> RevertTweaksAsync(
        IEnumerable<SystemTweak> tweaks,
        bool dryRun,
        Action<string>? log = null)
    {
        LastRevertNeedsRestart = false;
        LastRevertNeedsExplorerRestart = false;

        int reverted = 0;
        var list = tweaks.ToList();

        foreach (var tweak in list)
        {
            if (tweak.RequiresAdmin && !ProcessRunner.IsAdministrator() && !dryRun)
            {
                log?.Invoke($"[略過] 還原「{tweak.Title}」需要系統管理員權限。");
                continue;
            }

            if (tweak.CustomActionId == "hibernation")
            {
                if (dryRun)
                {
                    log?.Invoke("[模擬預覽] 將執行 powercfg /h on 恢復系統休眠。");
                    reverted++;
                }
                else
                {
                    var res = await ProcessRunner.RunAsync("powercfg.exe", "/h on");
                    bool confirmed = res.Success && IsHibernationEnabled();
                    log?.Invoke(confirmed ? "[還原] 已重新啟用系統休眠。" : $"[失敗] 恢復休眠失敗：{res.StdErr} {res.StdOut}".Trim());
                    if (confirmed) reverted++;
                }
                continue;
            }

            if (dryRun)
            {
                log?.Invoke($"[模擬預覽] 將還原「{tweak.Title}」為系統預設值。");
                reverted++;
                continue;
            }

            try
            {
                foreach (var op in tweak.Operations)
                {
                    using var baseKey = OpenBaseKey(op.Hive);
                    if (op.CreateEmptyKeyOnly && op.DeleteOnRevert)
                    {
                        var parentPath = op.SubKeyPath.Contains(@"\InprocServer32", StringComparison.OrdinalIgnoreCase)
                            ? op.SubKeyPath[..op.SubKeyPath.LastIndexOf(@"\InprocServer32", StringComparison.OrdinalIgnoreCase)]
                            : op.SubKeyPath;
                        baseKey.DeleteSubKeyTree(parentPath, throwOnMissingSubKey: false);
                        continue;
                    }

                    using var subKey = baseKey.OpenSubKey(op.SubKeyPath, writable: true);
                    if (subKey is null) continue;

                    if (op.DeleteOnRevert)
                    {
                        subKey.DeleteValue(op.ValueName, throwOnMissingValue: false);
                    }
                    else if (op.DefaultValue is not null)
                    {
                        subKey.SetValue(op.ValueName, op.DefaultValue, op.ValueKind);
                    }
                }

                if (IsTweakApplied(tweak))
                    throw new InvalidOperationException("還原後重新讀取，設定仍未改變，可能受群組原則或防護軟體管控。");

                if (tweak.RequiresRestart) LastRevertNeedsRestart = true;
                if (tweak.RequiresExplorerRestart) LastRevertNeedsExplorerRestart = true;

                log?.Invoke($"[已還原] {tweak.Title} 已恢復為 Windows 預設值。");
                reverted++;
            }
            catch (Exception ex)
            {
                log?.Invoke($"[失敗] 還原「{tweak.Title}」失敗：{ex.Message}");
            }
        }

        if (!dryRun)
        {
            if (LastRevertNeedsRestart)
                log?.Invoke("[提示] 部分已還原的進階設定需重新開機後生效。");
            else if (LastRevertNeedsExplorerRestart)
                log?.Invoke("[提示] 部分已還原的介面設定需重新啟動檔案總管後生效。");
        }

        RefreshStatus(list);
        return reverted;
    }
}
