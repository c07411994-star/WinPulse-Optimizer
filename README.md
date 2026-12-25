# WinPulse v2.11.0 — Windows 一鍵系統優化與維護工具

輕量、原生、開源、零廣告且支援**完整一鍵還原**與**隨身攜帶模式（Portable）**的 Windows 10 / 11 系統優化桌面應用程式（C# WPF / .NET 9，零外部 NuGet 相依套件）。

## 設計理念與參考開源專案
借鏡 GitHub 主流開源系統工具的安全調校經驗重新獨立開發：
- **ChrisTitusTech/winutil**：模組化系統微調與修復流程
- **hellzerg/optimizer**：輕量原生桌面 UI、隱私保護與 DNS 快速切換
- **Raphire/Win11Debloat**：安全、不破壞核心服務的預載 UWP 清理策略
- **farag2/Sophia-Script-for-Windows**：嚴謹可逆的還原與備份原則

## 核心功能一覽
- **系統總覽與一鍵安全優化**
  - 四張可點擊互動 KPI 卡片（作業系統與硬體規格、記憶體即時排行與結束工作、所有磁碟 SSD/HDD 健康狀態、安全優化進度與暫存明細）。
  - 透明化 **0～100 系統健康評分**、**模擬預覽模式（Dry-Run 頂部提示橫幅）**、**關閉常駐系統匣**、**單一實例防雙開自動喚醒（支援跨權限 ACL）**、**個人偏好設定原子寫入持久化（`settings.json`）**、**開機靜默常駐（`--minimized`）**、**點擊版本號檢查 GitHub 新版**，以及超迷你 **218×34 桌面懸浮效能條**。
- **空間清理與大檔案管理**
  - 安全暫存與快取清理（`%TEMP%`、`Windows\Temp`、Windows Update 下載快取、縮圖、WER 傾印、DirectX、Edge/Chrome 網頁暫存、資源回收筒）。
  - **WinSxS 系統元件深度清理**（`DISM /StartComponentCleanup` ＋ 空間預分析與即時百分比進度條）。
  - **大檔案空間分析器**（前 25 名吃空間大檔案，一鍵開啟所在資料夾）。
  - **重複大檔案（三階段 SHA-256 比對）與空資料夾清理**（自動保留原檔、移除項目一律安全移至資源回收筒）。
- **效能調校、磁碟最佳化與智慧記憶體**
  - 電源計畫快速切換（平衡／高效能／自動解鎖終極效能）。
  - **智慧記憶體監控與自動釋放**（每 2 秒即時偵測 CPU/RAM，可設定門檻自動溫和整理工作集並附 5 分鐘冷卻）。
  - **智慧磁碟最佳化**（自動區分 SSD 執行安全 `ReTrim`、HDD 執行磁碟重組，並監控硬碟健康度）。
  - **無損開機啟動項管理器**（採用與工作管理員相同的 `StartupApproved\Run` 旗標）。
- **隱私保護與預載 UWP 清理**
  - 停用遙測、廣告 ID、推廣建議、Bing 搜尋、靜默推播 App、活動歷程、Copilot、小工具等，並可安全移除預載 UWP App。
- **軟體管理中心（`winget` 更新 ＋ 傳統軟體反安裝）**
  - 掃描過期應用程式並支援勾選批次靜默更新與**即時取消**。
  - **傳統 Win32 軟體反安裝管理器**：完整讀取 64/32 位元與使用者已安裝軟體，支援即時關鍵字搜尋、依大小／安裝日期排序、呼叫官方反安裝並貼心檢查殘留目錄（安全移至資源回收筒）。
  - 內建**啟動時自動靜默檢查 GitHub 新版與一鍵內建自動更新**（自動辨識 Light／Standalone 版本、串流下載並進行 **SHA-256 數位指紋校驗**、零腳本原生原子替換含失敗回滾並自動重啟，同時保留前往網頁手動下載備援）。
- **網路診斷與系統修復**
  - DNS 快速切換（Cloudflare / Google / Quad9 / AdGuard / DHCP，並可還原原本的 DNS）、**Ping 智慧延遲診斷與一鍵後續建議**、Winsock/TCP-IP 重設、`sfc /scannow`、`DISM /RestoreHealth`、重啟檔案總管。
- **備份還原與定期自動維護**
  - 每次登錄檔變更自動留存倒序可還原 JSON 快照，並支援 Windows 系統還原點與 **原生工作排程器無頭安全自動維護（`--run-maintenance`）**。

## v2.11.0 掃描與清理
- **掃描可以取消**：暫存空間、大檔案、重複檔案與空資料夾掃描時，狀態列會出現「取消掃描」。取消後保留原本的結果，不會顯示只掃到一半的清單。
- **保留 24 小時內的暫存檔**：清理 `%TEMP%` 與 `Windows\Temp` 時，保留最近建立或修改過的檔案，避免影響正在進行的安裝或尚未存檔的工作。手動清理、一鍵優化與自動維護都適用。

## v2.10.0 可靠度與安全
- **自動維護改用一般權限**：排程不再以最高權限執行，避免其他程式替換執行檔後取得管理員權限。舊版以最高權限建立的排程，會在下次自動執行，或以系統管理員模式開啟 WinPulse 時改為一般權限。
- **自動維護項目調整**：系統碟最佳化與 `Windows\Temp` 清理需要管理員權限，已移出自動維護，仍可在程式內手動執行。Windows 內建的「最佳化磁碟機」預設也會每週執行。
- **變更後驗證**：建立或移除排程、套用或還原調校、切換 DNS 之後，都會重新讀取系統狀態，確認生效才顯示完成。
- **還原原本 DNS**：變更 DNS 前會自動備份該介面卡的設定，包含手動指定的 IPv4 與 IPv6 位址。連續切換多次後，仍可還原為最初的設定。
- **修正當機與亂碼**：讀取 `netsh`、`powercfg` 等指令的輸出時，中文可能變成亂碼；在英文等語系的 Windows 上，還可能使程式當掉。

## v2.9.1 問題修正
- **PowerShell 功能修正**：2.9.0 的系統還原點、自動維護排程與 UWP 移除，可能沒有真正執行就結束。升級後請重新啟用一次自動維護排程，並確認重要的還原點是否存在。
- **自動更新**：替換檔案失敗後重試，不會再刪掉唯一完好的舊版。獨立版只會下載獨立版；Release 沒有 `SHA256SUMS.txt` 時，改為開啟下載頁面。
- **暫存清理**：保留 `%TEMP%\.net`、程式所在目錄與資料目錄，避免刪到執行中程式的元件或還原快照。
- **備份還原**：每項調校寫入前先儲存快照。還原點因 Windows 的 24 小時限制被略過時，會直接說明。
- **操作確認**：作業執行中結束程式、重設網路前會先詢問。刪除重複檔前會再次核對檔案大小。

## v2.9.0 攜帶版一鍵落地安裝至本機 ＋ 原生解除安裝整合
- **攜帶版一鍵轉本機版**：點擊側邊欄綠色 `攜帶版` 徽章，或前往「備份還原 → 自動維護與啟動設定 → 部署模式與本機安裝」，即可開啟本機落地安裝視窗（預設安裝至 `%LocalAppData%\Programs\WinPulse`，亦支援自訂資料夾以配合防毒排除目錄）。
- **無痛遷移與系統整合**：自動將攜帶版 `Data\` 內的個人設定與登錄檔還原快照遷移至 `%LocalAppData%\WinPulseOptimizer\`；以原生 Windows Shell COM 建立「開始功能表」與「桌面」捷徑（零外部腳本）；自動同步既有的開機啟動與定期維護排程路徑。
- **Windows「已安裝的應用程式」標準整合**：註冊標準 HKCU 解除安裝項目（且每次一鍵自動更新後自動同步版本號），支援從 Windows 設定或軟體內一鍵乾淨移除（預設可選擇保留登錄檔備份快照）。

## v2.8.0 一鍵內建自動更新（SHA-256 校驗＋原生零腳本重啟）
- **一鍵自動更新**：發現新版後可直接於頂部橫幅或版本檢查視窗點選「一鍵立即更新」，自動匹配目前使用的 Light 或 Standalone 攜帶版壓縮包，顯示即時下載進度並支援隨時取消。
- **高安全性與防毒友善**：GitHub Actions 同步產出 `SHA256SUMS.txt` 供下載後強制比對雜湊值；暫存全程存放於程式同目錄 `_update_staging\`（不寫入 `%TEMP%`）、完全無 `.bat`/`.cmd`/PowerShell 替換腳本，改由原生 `.NET` 交棒原子替換並保留 `.old` 失敗自動回滾，且完整保留既有 `portable.mode` 與 `Data\` 資料。

## v2.7.0 穩定性、安全性與介面升級
- **資料安全防護**：重複檔案掃描排除重疊目錄、NTFS 硬連結與 OneDrive 雲端預留檔；回收筒移入升級至 `IFileOperation` 並預檢容量，絕不靜默永久刪除；空資料夾清理前即時二次複檢；軟體反安裝殘留掃描僅於主程式確實移除後觸發，嚴格阻擋系統關鍵目錄與共用目錄。
- **核心穩定性**：修復背景喚醒執行緒與系統匣 GDI 控制代碼洩漏、強化 PowerShell 管線防死鎖與例外自動清理子行程、全面改用凍結筆刷（Frozen Brush）消除每 2 秒記憶體抖動，並加入全域未攔截例外防護。
- **介面與互動優化**：修復不確定進度條動畫、水平捲軸與 980px 響應式重疊問題；強化清單虛擬化、搜尋防抖動（Debounce）、鍵盤焦點指示、模擬預覽頂部提示橫幅與空狀態引導。

## 攜帶版（Portable Mode）使用方式
前往本專案的 **[Releases](../../releases)** 頁面下載攜帶版 ZIP：
1. **輕量攜帶版（~200 KB）**：需電腦已安裝 [.NET 9 Desktop Runtime (x64)](https://dotnet.microsoft.com/download/dotnet/9.0)。
2. **完全獨立攜帶版（Self-Contained，由 GitHub Actions 自動建置）**：內含完整執行期，免裝任何元件隨插即用。

解壓縮後目錄中內含 `portable.mode` 標記檔，程式會自動啟用**攜帶版模式**（側邊欄顯示綠色 `攜帶版` 徽章），所有備份快照與維護紀錄均儲存於程式旁的 `Data\` 資料夾中，不在目標電腦殘留設定檔。

## 本機自行從原始碼建置
需求：Windows 10 / 11 與 [.NET 9 SDK](https://dotnet.microsoft.com/download/dotnet/9.0)

```powershell
# 編譯並執行
dotnet build -c Release
dotnet run -c Release

# 執行測試
dotnet test tests/WinPulseOptimizer.Tests

# 發佈單一獨立可執行檔（輕量版）
dotnet publish -c Release -r win-x64 --self-contained false -p:PublishSingleFile=true -p:DebugType=none -p:DebugSymbols=false -o .\dist

# 發佈完全免裝 .NET 獨立可攜版
dotnet publish -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:EnableCompressionInSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:DebugType=none -p:DebugSymbols=false -o .\dist-standalone
```

## 授權條款
本專案採 [MIT License](LICENSE) 開源授權。
