# t8 序列埠協定（USART5 · 115200 8N1）

PC 上位機（`tools/EBikeStudio`）與 t8（STM32G0B1）之間的點對點二進位協定。

## 1. 實體層

| 項目 | 值 |
|---|---|
| 介面 | USART5：PD2 = RX、PD3 = TX（AF3），3.3V TTL |
| 格式 | 115200 baud、8N1、無流量控制 |
| 傳輸方向 | PC → t8：請求；t8 → PC：回應 + 週期遙測（事件） |
| 位元組序 | 多個位元組一律 little-endian（低 byte 先送） |

USB-TTL 轉接器接法：轉接器 TX → PD2、RX → PD3、GND → GND（不接 3.3V 若板子已自供電）。

## 2. 封包格式

```
+--------+--------+-----+-----+------------------+--------------+
| 0xA5   | 0x5A   | CMD | LEN | PAYLOAD[LEN]     | CRC16 (lo,hi)|
+--------+--------+-----+-----+------------------+--------------+
   SOF 2 bytes        1B    1B    0..48 bytes      2B
```

- `CMD`
  - `0x01..0x3F`：請求（PC → t8）
  - `0x80 | CMD`：該請求的回應（t8 → PC）
  - `0x40..0x7F`：非同步事件（t8 → PC）
- `LEN`：payload 長度，上限 48（`HOSTLINK_MAX_PAYLOAD`）
- `CRC16`：CRC-16/CCITT-FALSE（poly `0x1021`、init `0xFFFF`、無 reflect、無 xorout），
  計算範圍為 `CMD, LEN, PAYLOAD`（不含 SOF 與 CRC 本身），低 byte 先送。
- 回應的第一個 payload byte 一律是狀態碼：

| 狀態 | 值 | 說明 |
|---|---|---|
| `OK` | 0 | 成功 |
| `UNKNOWN_CMD` | 1 | 不認識的 CMD |
| `UNKNOWN_PARAM` | 2 | 不存在的參數 ID |
| `OUT_OF_RANGE` | 3 | 數值超出允許範圍 |
| `BAD_LENGTH` | 4 | payload 長度不符 |
| `FLASH_ERROR` | 5 | 寫入 Flash 失敗 |
| `NOT_SUPPORTED` | 6 | 目前狀態不支援 |

## 3. 請求與回應

| CMD | 名稱 | 請求 payload | 回應 payload（首 byte 為狀態） |
|---|---|---|---|
| `0x01` | PING | 無 | 狀態, u8 proto_ver, u8 fw_major, u8 fw_minor, u8 fw_patch, u8 node_id, u8 caps, u16 max_payload |
| `0x02` | GET_PARAM | u16 id | 狀態, u16 id, i32 value |
| `0x03` | SET_PARAM | u16 id, i32 value | 狀態, u16 id, i32 applied_value |
| `0x04` | SAVE_PARAMS | 無 | 狀態（把目前參數寫入 Flash） |
| `0x05` | RESET_PARAMS | 無 | 狀態（回復預設值，僅 RAM，需再 SAVE） |
| `0x10` | STREAM_START | u16 period_ms | 狀態, u16 period_ms（10..2000） |
| `0x11` | STREAM_STOP | 無 | 狀態 |
| `0x12` | TARE | 無 | 狀態, i32 tare_offset（以目前荷重元讀值為零點） |

`PING` 回應的固定資訊：

- `proto_ver` = 1，`fw` = 1.0.0，`node_id` = 8（t8），`max_payload` = 48
- `caps` 位元遮罩：bit0 編碼器、bit1 荷重元（HX710）、bit2 加速度計、bit3 過流保護
  （目前韌體實作 0x0B：編碼器 + 荷重元 + 過流）

## 4. 事件

### `0x40` TELEMETRY（t8 → PC，週期性，LEN = 24）

由 `STREAM_START` 啟動，`STREAM_STOP` 停止。未啟動時不送。

| offset | size | 型別 | 欄位 | 說明 |
|---|---|---|---|---|
| 0 | 4 | u32 | `tick_ms` | `HAL_GetTick()`，ms |
| 4 | 2 | i16 | `rpm` | 輸出軸轉速（已平滑），rpm |
| 6 | 2 | i16 | `speed_kmh_x10` | 車速 ×10（0.1 km/h） |
| 8 | 4 | i32 | `count` | 四倍頻累積計數 |
| 12 | 4 | i32 | `loadcell_raw` | HX710 最新原始讀值（24-bit 有號；無新資料時為上一次值） |
| 16 | 2 | i16 | `accel_x` | QMA6100P X 原始值（未初始化時為 0） |
| 18 | 2 | i16 | `accel_y` | QMA6100P Y |
| 20 | 2 | i16 | `accel_z` | QMA6100P Z |
| 22 | 1 | i8 | `dir` | 最近一次方向（+1 / -1 / 0 = 靜止） |
| 23 | 1 | u8 | `flags` | bit0：`loadcell_raw` 至少收到過一次；bit1：編碼器活動中（rpm != 0） |

## 5. 參數表

所有參數值在協定中一律是 `i32`，還原成工程單位由上位機的 schema 決定。

| ID | key | 名稱 | 單位 | 範圍 | 預設 | 說明 |
|---|---|---|---|---|---|---|
| `0x0001` | `wheel_circ_mm` | 輪周長 | mm | 500..4000 | 1900 | 車速換算用 |
| `0x0002` | `encoder_dir_sign` | 編碼器方向 | ±1 | -1 / 1 | 1 | 反了就設 -1 |
| `0x0003` | `stream_period_ms` | 遙測週期 | ms | 10..2000 | 50 | 事件封包送出間隔 |
| `0x0004` | `encoder_timeout_ms` | 靜止判定時間 | ms | 50..2000 | 200 | 超過此時間無邊緣視為靜止 |
| `0x0005` | `overcurrent_ma` | 過流閾值 | mA | 1000..33000 | 20000 | 換算 DAC1 門檻（見 `mc_protection.c`） |
| `0x0006` | `tare_offset` | 荷重元零點 | counts | -8388608..8388607 | 0 | 淨值 = (raw - offset) × sign |
| `0x0007` | `loadcell_scale_x100` | 荷重元比例 | counts/kg ×100 | 0..100000000 | 0 | 0 = 未校正，上位機只顯示 raw |
| `0x0008` | `loadcell_sign` | 荷重元方向 | ±1 | -1 / 1 | 1 | 拉力/壓力符號 |

`SET_PARAM` 會立即生效（編碼器/過流門檻）但只存在 RAM；`SAVE_PARAMS` 才寫入 Flash 最後一頁
（`FLASH_BASE + FLASH_SIZE - 2KB`），上電時 `Params_Init()` 會驗證 magic + CRC32 後載入。

## 6. 建議連線流程

1. 開啟序列埠（115200 8N1），送 `PING`，檢查回應 `fw` 與 `node_id`。
2. `GET_PARAM` 讀取全部參數 ID，填參數表。
3. `SET_PARAM` 修改需要調整的參數；滿意後 `SAVE_PARAMS`。
4. `STREAM_START(period_ms)` 開始即時波形；上位機錄製成 CSV。
5. `TARE` 做荷重元歸零（空載時呼叫），再 `SAVE_PARAMS`。
