# WinPulse 工作規範

C# WPF / .NET 9 的 Windows 系統優化工具。程式會變更使用者的系統，因此以安全、可還原、結果屬實為優先。回覆、commit、PR 與文件一律使用繁體中文。

## 工作流程

1. **找原因**：先重現問題或找到證據，再修改。無法重現時，說明推測的依據和不確定的部分。
2. **先寫測試**：新功能與修正先寫會失敗的測試，確認失敗原因正確後再實作。
3. **本機檢查**：建置須 0 警告，測試須全部通過。
4. **推送到工作分支**：等 Windows CI 跑完，讀記錄確認測試有實際執行。失敗時修正原因，不略過或停用測試。
5. **回報**：說明改了什麼、有什麼代價、哪些還沒測過，再詢問是否開 PR。

### 需要使用者決定的事

- 開 PR、合併、發佈都要使用者明確同意，同意只適用於當次。
- 使用者說「CI 通過就合併」時，確認所有檢查通過、PR 的最新 commit 就是測試過的那一個，才合併。合併後確認 `main` 的版本號與內容。
- 標籤與 Release 由使用者在 GitHub 網頁建立或編輯。權限被拒時直接說明，不改用其他途徑。

## 指令

```bash
# 建置（非 Windows 環境需加 EnableWindowsTargeting）
dotnet build WinPulseOptimizer.csproj -c Release -p:EnableWindowsTargeting=true -warnaserror

# 測試（Windows 專用項目在其他系統會略過）
dotnet test tests/WinPulseOptimizer.Tests -c Release
```

WPF 無法在 Linux 執行。介面、登錄檔、排程與更新流程以 Windows CI 或實機結果為準，不能只憑建置成功就說已驗證。

以下測試只能在拋棄式 CI 執行，不要在使用者的電腦上跑：

- `SystemTests`（`WINPULSE_SYSTEM_TESTS=1`）：會變更排程、登錄檔與網路介面卡。
- `tests/update-e2e.ps1`：會下載正式版並結束所有 WinPulse 程序。

為了診斷而暫時修改的 CI 或測試，找到原因後要還原。

## 程式原則

### 變更系統

- 變更前先備份原設定，無法備份就不變更。
- 變更後重新讀取系統狀態，確認生效才顯示成功。
- 模擬預覽（Dry-Run）不得變更任何東西。
- 只有唯讀掃描提供取消。取消時丟出例外並保留原有結果，不回傳掃到一半的清單。

### 權限與程序

- 排程一律使用一般權限，不以最高權限執行使用者可改寫的檔案。
- PowerShell 腳本透過 `ProcessRunner` 從標準輸入傳入，不使用 `-EncodedCommand` 或 `-ExecutionPolicy Bypass`。插入腳本的文字使用 `PowerShellScript.ToLiteral`。
- P/Invoke 傳遞字元緩衝區時明確指定 `CharSet.Unicode`。

### 刪除檔案

- 清理暫存檔一律經過 `SafeFileCleaner`：不跟隨連結、避開受保護目錄，並保留 24 小時內的暫存檔。
- 重複檔案與空資料夾移至資源回收筒，刪除前再核對一次。

### 自動更新

- 必須以 `SHA256SUMS.txt` 驗證下載檔。獨立版不可更新為輕量版。
- 替換失敗時保留原版，不反覆重試。
- 不可更改 Release 附件檔名、`SHA256SUMS.txt` 格式或 `--apply-update` 的參數順序，已發佈的舊版依賴它們。
- 新版公開後約 1～2 分鐘才有附件，不可把這段期間當成沒有下載檔。

### 其他

- 主程式不加入外部 NuGet 套件。
- 修改既有檔案時保留原本的換行格式與編碼。
- 可獨立測試的邏輯不要依賴 WPF，並在測試專案的 csproj 連結原始碼。

## 版本與發佈

版本號的唯一來源是 `WinPulseOptimizer.csproj` 的 `<Version>`。只有修正時增加第三碼，有新功能或行為改變時增加第二碼。

### 準備新版

1. 更新 `<Version>`、`README.md` 標題，並在 README 新增該版說明。
2. PR 內文寫明變更內容、驗證結果與需要實機確認的項目。
3. 合併後，提供已填好標籤的發佈連結和完整的 Release 說明：
   `https://github.com/c07411994-star/WinPulse-Optimizer/releases/new?tag=vX.Y.Z&target=main&title=vX.Y.Z`

標籤必須是 `v` 加上 `<Version>`，否則發佈流程會失敗。

### Release 說明格式

```markdown
## 本版重點

- 使用者會看到的改變，以及對他們的影響

### 升級說明
升級後需要做的事；沒有就省略

### 下載說明
- `WinPulse-Portable-Light-win-x64.zip`：輕量版，需先安裝 .NET 9 Desktop Runtime (x64)
- `WinPulse-Portable-Standalone-win-x64.zip`：獨立版，不需安裝 .NET
- `SHA256SUMS.txt`：兩個 ZIP 的 SHA-256 雜湊值，供核對下載檔案
```

說明不必包含 PR 清單，發佈流程會自動產生。已知問題要寫明影響範圍與修正版本。

### 發佈後檢查

- 標籤指向 `main` 上預期的 commit，且是最新版，不是草稿或預先發行版。
- 發佈流程全部通過，三個附件都在。
- 下載兩個 ZIP，核對 SHA-256、執行檔版本與附帶的 README。
- Release 說明完整，沒有重複，也沒有只剩 PR 標題。

## 文字風格

- 直接寫功能、條件與影響，不用宣傳語。
- 不寫沒有驗證過的效果。推測要標明是推測。
- 文件與介面文字使用台灣用語，並說明使用者看得到的結果。
