# 投上來 AirPlay（Android 版）

讓 **Android 平板、大螢幕觸控顯示器或電視盒** 搖身一變成為區網 **AirPlay 螢幕鏡像接收端**，最多支援 **4 台 iPhone / iPad 同時投影**，內建馬卡龍教學介面、手寫畫筆標註、隨機投影密碼與硬體影音解碼，專為教室教學與簡報互動設計。

> **Made by [阿剛老師](https://kentxchang.blogspot.tw)** · 目前版本：`v1.0.7`（Android 7.0 / API 24 以上）

## 📥 立即下載安裝（APK）

- **直接下載最新版 APK**：[tw.kentxchang.toushanglaiairplay-Signed.apk (v1.0.7, 45.26 MB)](https://github.com/kentxchang-goedutw/kent-airplay-tools-android/releases/download/v1.0.7/tw.kentxchang.toushanglaiairplay-Signed.apk)
- **版本發佈頁（Releases）**：https://github.com/kentxchang-goedutw/kent-airplay-tools-android/releases/latest

> 安裝提示：下載後在 Android 裝置點擊 APK 即可安裝（首次安裝若系統提示安全性警告，請允許「安裝未知來源應用程式」）。

---

## ✨ 安卓版主要功能

### 1. 多裝置區網 AirPlay 螢幕鏡像（最多 4 台同時投影）
- 支援同一個 Wi-Fi / 區網內的 iPhone、iPad 直接從控制中心「螢幕鏡像輸出」連線，不需在 iOS 端安裝任何額外 App。
- 自動向 Android 系統取得 `WifiManager.MulticastLock`，穩定進行 mDNS 服務廣播。
- 上方工具列可直接自訂 **AirPlay 顯示名稱** 並即時套用，並同步顯示本機區網 IP 與連線狀態綠燈。

### 2. 智慧動態排版與畫面切換
- **✨ 自動排版（預設）**：依實際連線裝置數量自動調整版面：
  - **0～1 台**：單一滿版顯示
  - **2 台**：左右雙分割
  - **3～4 台**：2×2 四分割
- **⊞ 四格模式**：強制維持四宮格顯示。
- **單一裝置最大化**：點選上方 `● 1`～`● 4` 按鈕，或直接點擊個別投影框的「最大化」按鈕，即可將該台裝置放大呈現；切換版面與全螢幕時會保留 `TextureView` Surface，**不會造成畫面中斷或重連**。
- **↔ 比例 / 填滿**：一鍵切換「維持原始比例」或「拉伸填滿畫面」（偏好設定會自動記憶）。

### 3. Android 原生硬體 H.264 影像與 AAC 音訊解碼
- **影像解碼（`AndroidH264Decoder`）**：透過 Android 原生 `MediaCodec` 硬體 H.264 解碼直接渲染至 `TextureView` Surface，於 Android 11 以上自動啟用 `low-latency` 低延遲模式；若特定機型硬體解碼失敗，會自動切換至軟體解碼器（`c2.android.avc.decoder` / `OMX.google.h264.decoder`）確保相容性。
- **音訊解碼（`AndroidAacDecoder`）**：使用 Android 內建 `MediaCodec`（FDK-AAC）即時解碼 AirPlay 鏡像音訊（支援 **AAC-ELD** 與 **AAC-LC**），讓 YouTube、教學影片與音樂聲音同步播放。

### 4. 個別裝置獨立控制
每一個投影框皆採專屬馬卡龍四色識別（晴空藍、薰衣草紫、薄荷綠、蜜桃橘），並提供獨立操作列：
- **🔊 / 🔇 獨立靜音**：多台裝置同時投影時，可只開啟特定一台的聲音。
- **⟳ 手動旋轉 90°**：針對部分舊版 iOS/iPadOS 畫面方向異常時可快速旋轉校正。
- **⛶ 最大化 / ✕ 中斷連線**：即時放大或踢除單一裝置，並顯示裝置名稱、解析度與即時 FPS。

### 5. 隨機投影密碼保護（PIN 碼）
- 點選工具列 **「🔓 密碼：關」** 即可啟用 4 位數隨機投影密碼，避免教室中學生誤連或搶投。
- 啟用後畫面上方會顯示醒目的 **浮動密碼膠囊**（一般模式與全螢幕皆可見），點選密碼膠囊或工具列 **「🔄 換碼」** 即可立即重新產生新密碼；有裝置嘗試連線時也會顯示密碼提示。

### 6. 螢幕手寫畫筆標註工具（一般模式與全螢幕皆可用）
- 點選工具列或全螢幕右上角的 **「✏️ 畫筆」** 即可展開右側浮動標註面板（`DrawingOverlayView`）：
  - **4 種工具模式**：`👆 游標`（恢復正常點擊投影畫面）、`✏️ 畫筆`（平滑曲線手寫）、`🖍 螢光`（半透明螢光標記）、`🧹 橡皮`（滑過筆畫即可擦除）。
  - **6 種教學高辨識色**：草莓紅、蜜桃橘、檸檬黃、薄荷綠、晴空藍、純白色。
  - **3 段筆畫粗細**：細（6px）、中（12px）、粗（22px）。
  - **操作輔助**：`↩ 復原` 上一筆、`🗑 清除` 全部筆跡、`✕ 收合` 面板（收合時可保留目前選取的工具狀態）。

### 7. 沉浸式全螢幕模式
- 點選 **「⛶ 全螢幕」** 隱藏頂部工具列、底部狀態列及 Android 系統狀態列／導覽列，專注呈現投影內容。
- 全螢幕右上角保留半透明浮動膠囊（**`✏️ 畫筆`** 與 **`❐ 退出全螢幕`**），教學過程中不必退出全螢幕也能隨時書寫標註。

### 8. 連線記錄檢視與 TXT 匯出
- 點選 **「📄 記錄」** 可查看即時 AirPlay 連線與影音解碼狀態（保留最近 300 筆）。
- 支援一鍵 **「💾 存成 TXT」**，將記錄檔匯出至裝置的「下載（Downloads）」資料夾，方便連線排錯。

### 9. 教學友善細節
- 內建 `KeepScreenOn` 防止課堂投影期間螢幕自動休眠關閉。
- 預設橫向大螢幕排版（`UserLandscape`），適合 Android 平板、大型觸控電視（大屏）與 Android TV 盒。

---

## 📱 系統需求與權限

- **系統版本**：Android 7.0（API 24）或以上（建議 Android 10+ 獲得最佳低延遲與檔案匯出體驗）
- **網路環境**：Android 裝置與 iPhone / iPad 需連線至**同一個區網（Wi-Fi / LAN）**
- **使用權限**：
  - `INTERNET`、`ACCESS_NETWORK_STATE`、`ACCESS_WIFI_STATE`：建立區網 AirPlay 接收服務
  - `CHANGE_WIFI_MULTICAST_STATE`：啟用 mDNS 區域網路廣播，讓 iOS 搜尋得到裝置
  - `WAKE_LOCK`：投影期間保持螢幕常亮

---

## 🛠️ 專案結構與技術架構

本專案使用 **C# / .NET 10 for Android (`net10.0-android`)** 開發：

```text
TouShangLaiAirPlay.Android/
├── MainActivity.cs                 # 主介面、動態排版、全螢幕、PIN 碼與日誌管理
├── AndroidManifest.xml             # Android 權限與應用程式設定
├── TouShangLaiAirPlay.Android.csproj
├── Audio/
│   ├── AirPlayAudioSession.cs      # AirPlay UDP RTP 音訊接收、解密與播放
│   └── AndroidAacDecoder.cs        # Android MediaCodec AAC-ELD / AAC-LC 解碼器
├── Video/
│   └── AndroidH264Decoder.cs       # Android MediaCodec H.264 硬體/軟體 Surface 解碼器
├── UI/
│   ├── DeviceSlotView.cs           # 單一裝置投影卡片（TextureView、靜音、旋轉、最大化）
│   └── DrawingOverlayView.cs       # 透明手寫畫筆與螢光筆標註圖層
└── Resources/
    └── values/styles.xml           # 應用程式樣式
```

> **編譯提醒**：`.csproj` 透過相對路徑連結共用核心（`..\AirPlay\**\*.cs`、`..\AppSettings.cs`、`..\AirPlay\Resources\table_s*.bin` 與 `..\Assets\app.png`），建置 APK 前請確認已安裝 `.NET 10 SDK` 與 `android` 工作負載（`dotnet workload install android`），並備妥共用核心檔案。

---

## 📄 授權條款

本軟體採用 **創用 CC 姓名標示-非商業性-相同方式分享 4.0 國際授權條款（[CC BY-NC-SA 4.0](https://creativecommons.org/licenses/by-nc-sa/4.0/deed.zh-hant)）** 釋出：
- 歡迎免費教學使用與分享，唯請保留原作者署名（**Made by 阿剛老師**）且不得作為商業用途。
- 第三方相依套件（BouncyCastle、Makaretu.Dns.Multicast 等）依其各自開源授權條款使用。
