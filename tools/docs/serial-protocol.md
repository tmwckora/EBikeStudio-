# EBike Studio 通訊協定（UART ASPEP／CAN BUS）

上位機 `tools/EBikeStudio` 同時支援兩種實體埠，**啟動時先選擇埠別**，再依所选埠進行通訊：

| 模式 | 實體層 | 協定 | 用途 |
|------|--------|------|------|
| UART | USART3，921600 8N1 | ST MCSDK **ASPEP + MCP** | 馬達監控與控制（握手、讀狀態、啟停／調速／故障確認） |
| CAN  | FDCAN1，Classic CAN 500 kbit/s | 自訂 **can_motor** 幀（0x100~0x104） | 馬達監控與控制＋輪徑／輪周／里程 |
| 模擬 | 無 | 內部訊號產生器 | 離線展示參數表、波形、CSV 錄製／回放 |

韌體端對應：`D:\allen\FW`（`Src/usart.c`、`Src/aspep.c`、`Src/mcp.c`、`Src/sync_registers.c`、`STM32CubeIDE/UserApp/can_motor.c`、`Src/fdcan.c`）。

---

## 1. UART — ASPEP + MCP

### 1.1 實體層
- USART3，**921600 baud、8N1**，腳位 PB10 (RX)／PB11 (TX)，DMA 收發。
- 上位機以 `System.IO.Ports` 開啟相同鮑率；位元組流皆為 **little-endian**。

### 1.2 ASPEP 封包
每個封包以 4-byte header 開頭：

```
bit 31..28 : CRC-4（多項式 x^4+x+1，對低 28 bit 計算）
bit 27..0  : 依封包型別而定
bit 3..0   : 封包型別
```

| 型別 | 值 | 方向 | 說明 |
|------|----|------|------|
| BEACON | 0x5 | 雙向 | 能力協商，header-only |
| PING | 0x6 | 雙向 | 建立連線，header-only |
| DATA_PACKET | 0x9 | 主機→韌體 | 資料封包，後接 payload |
| SYNC (ACK) | 0xA | 韌體→主機 | 同步回應，後接 payload |
| NACK | 0xF | 韌體→主機 | 錯誤回報，header-only |

- **CRC-4**：實作見 `EBike.Core/Protocol/Aspep.cs`（移植自韌體 `CRC4_Lookup8`／`CRC4_Lookup4` 查表）。驗證方式：對完整 32-bit header 再算一次 CRC，結果為 0 即有效。
- **DATA header**：`(payload_len << 4) | type`，len 佔 bit 4..16（13 bit）。本專案 `DATA_CRC=0`，payload 後**不**附加資料 CRC。
- **BEACON header**：`0x5 | version<<4 | DATA_CRC<<7 | RX_maxSize<<8 | TXS_maxSize<<14 | TXA_maxSize<<21`。
- **PING header**：`0x6 | cBit<<4 | cBit<<5 | Nbit<<6 | Nbit<<7 | ipID<<8 | packetNumber<<12`。

### 1.3 能力協商與連線流程
韌體能力（`mcp_config.c`）：`version=0、DATA_CRC=0、RX_maxSize=3、TXS_maxSize=3、TXA_maxSize=0`（同步 payload 上限 128 byte）。主機 BEACON 必須相符，基底值為 **0x0000C305**（再加 CRC-4）。

```
主機 ── BEACON ──▶ 韌體      （IDLE → CONFIGURED，韌體回 BEACON）
主機 ◀─ BEACON ── 韌體
主機 ── PING ────▶ 韌體      （CONFIGURED → CONNECTED，韌體回 PING）
主機 ◀─ PING ──── 韌體
主機 ── DATA(MCP 請求) ─▶ 韌體
主機 ◀─ SYNC(MCP 回應) ── 韌體
```

### 1.4 MCP 幀
ASPEP DATA payload 內即 MCP 幀：

```
[2-byte header][payload...]
header = command | motor   （motor1 低位元 = 1；command 佔高 bits）
```

常用命令（`mcp.h`）：

| 命令 | 值 | 說明 |
|------|----|------|
| GET_MCP_VERSION | 0x00 | 讀協定版本 |
| SET_DATA_ELEMENT | 0x08 | 寫暫存器 |
| GET_DATA_ELEMENT | 0x10 | 讀暫存器 |
| START_MOTOR | 0x18 | 啟動 |
| STOP_MOTOR | 0x20 | 停止 |
| STOP_RAMP | 0x28 | 停止斜坡 |
| START_STOP | 0x30 | 依狀態啟／停 |
| FAULT_ACK | 0x38 | 故障確認 |
| SW_RESET | 0x78 | 軟體重置 |

**回應**：資料 bytes 之後補 **1 byte 狀態碼**（`0 = MCP_CMD_OK`）。執行型命令（START/STOP/FAULT_ACK）回應僅 1 byte 狀態。

### 1.5 DataID 與暫存器
DataID（2 byte）佈局：`bit 0..2 馬達（1=motor1）｜bit 3..5 型別｜bit 6..15 元素 ID`。
型別：`1=8bit(0x08)、2=16bit(0x10)、3=32bit(0x18)、5=RAW(0x28)`。

UART 模式週期輪詢的暫存器（motor1，見 `UartPollSet`）：

| 暫存器 | DataID | 型別 | 內容／單位 |
|--------|--------|------|-----------|
| MC_REG_STATUS | 0x49 | u8 | MCI 狀態（0 IDLE／4 START／6 RUN／8 STOP／10,11 FAULT） |
| MC_REG_SPEED_MEAS | 0x59 | i32 | 馬達機械轉速，**直接 rpm** |
| MC_REG_BUS_VOLTAGE | 0x591 | u16 | 匯流排電壓，**整數伏特 V** |
| MC_REG_HEATS_TEMP | 0x5D1 | i16 | 散熱片溫度，**°C** |
| MC_REG_FAULTS_FLAGS | 0x19 | u32 | 故障旗標 |
| MC_REG_ENCODER_SPEED | 0xB11 | i16 | 編碼器轉速 = rpm/6（還原需 **×6**） |

- **GET**：payload 為一串 2-byte DataID；回應依序回傳各暫存器資料＋狀態 byte。
- **調速（SET）**：寫 `MC_REG_SPEED_RAMP`（DataID 0x1A9，RAW），結構為
  `[u16 size=6][i32 目標 rpm][u16 斜坡 ms]`；斜坡 0 表示立即生效。
  韌體內部換算 `rpm * SPEED_UNIT / U_RPM`（SPEED_UNIT=10、U_RPM=60）。

### 1.6 故障旗標（`mc_type.h`）
`0x0002 過電壓｜0x0004 欠電壓｜0x0008 過溫度｜0x0010 啟動失敗｜0x0020 速度回授｜0x0040 過電流｜0x0080 軟體錯誤｜0x0400 驅動保護`。

---

## 2. CAN BUS — can_motor 協定

### 2.1 實體層
- FDCAN1，**Classic CAN、500 kbit/s、11-bit 標準 ID**，腳位 PA11 (RX)／PA12 (TX)，取樣點 87.5%。
- 上位機使用 **PEAK PCAN-USB**，透過 `PCANBasic.dll`（PCAN-Basic）P/Invoke；需先安裝 PEAK 驅動。
  通道 `PCAN_USBBUS1 = 0x51`，鮑率 `PCAN_BAUD_500K = 0x001C`。

### 2.2 ID 一覽
| ID | 方向 | 週期 | 說明 |
|----|------|------|------|
| 0x100 | 主機→驅動 | 事件 | 命令幀 |
| 0x101 | 驅動→主機 | 100 ms | 狀態幀 |
| 0x102 | 驅動→主機 | 100 ms | 故障幀 |
| 0x103 | 驅動→主機 | 100 ms | HALL／車速幀 |
| 0x104 | 驅動→主機 | 100 ms | 輪／里程幀 |

### 2.3 命令幀 0x100（8 byte）
```
byte 0    : opcode
byte 1..7 : 依 opcode（保留填 0）
```
| opcode | 名稱 | 參數 |
|--------|------|------|
| 0x00 | STOP | — |
| 0x01 | START | — |
| 0x02 | SET_SPEED | byte1..2 = i16 目標 rpm；byte3..4 = u16 斜坡 ms（0=保持） |
| 0x03 | ACK_FAULT | — |
| 0x04 | SET_WHEEL_DIA | byte1..2 = u16 輪徑 mm（50..3200） |
| 0x05 | SET_WHEEL_CIRC | byte1..2 = u16 輪周 mm（100..10000） |

> 注意：輪徑／輪周參數放在 **byte1..2**（以 `can_motor.c` 程式為準，`CanMotor_GetU16(&data[1])`）。
> SET_SPEED 的 rpm 會被韌體鉗制於 0..4500（`MAX_APPLICATION_SPEED_RPM`），負值視為 0。

### 2.4 狀態幀 0x101（8 byte）
```
byte 0..1 : i16 編碼器轉速 rpm（減速軸）
byte 2..3 : u16 輪速 rpm（PB12 脈衝，停止時 0）
byte 4..5 : i16 馬達機械轉速 rpm（MCSDK 估測）
byte 6    : MCI 狀態（0 IDLE／4 START／6 RUN／8 STOP／10,11 FAULT）
byte 7    : flags（bit0 運轉中／bit1 故障 active／bit2 故障未確認）
```

### 2.5 故障幀 0x102（4 byte）
```
byte 0..1 : u16 目前故障
byte 2..3 : u16 曾發生故障
```

### 2.6 HALL／車速幀 0x103（8 byte）
```
byte 0..1 : i16 HALL 機械轉速 rpm
byte 2..3 : u16 車速（0.1 km/h）
byte 4    : flags（bit0 HALL 可靠）
byte 5..7 : 保留 0
```

### 2.7 輪／里程幀 0x104（8 byte）
```
byte 0..3 : u32 里程 m
byte 4..5 : u16 目前輪周 mm
byte 6    : flags（bit0 脈衝活動）
byte 7    : 保留 0
```

---

## 3. 軟體實作對照

| 檔案 | 責任 |
|------|------|
| `EBike.Core/Protocol/Aspep.cs` | CRC-4、BEACON/PING/DATA 編解码、串流解析 |
| `EBike.Core/Protocol/Mcp.cs` | MCP 命令／DataID／GET/SET／調速幀、輪詢集合 |
| `EBike.Core/Protocol/CanProtocol.cs` | CAN 0x100~0x104 編解码、MCI 狀態／故障文字 |
| `EBike.Core/Transport/SerialTransport.cs` | UART 串列傳輸（921600 8N1） |
| `EBike.Core/Transport/PcanTransport.cs` | PCAN-Basic P/Invoke |
| `EBike.Core/Device/UartDeviceLink.cs` | ASPEP 握手＋MCP 輪詢＋控制命令 |
| `EBike.Core/Device/CanDeviceLink.cs` | PCAN 接收迴圈＋命令發送＋輪徑／輪周 |
| `EBike.Core/DeviceSample.cs` | 正規化取樣模型（各模式欄位子集） |
| `EBike.App/PortSelectWindow.xaml` | 啟動選埠（UART／CAN／模擬） |
| `EBike.App/MainWindow.xaml` | 各模式圖表／控制面板 |

### 各模式圖表
- **UART**：馬達轉速／匯流排電壓／散熱片溫度／編碼器轉速。
- **CAN**：馬達＋編碼器轉速／車速／輪速／累積里程。
- **模擬**：輸出轉速／車速／荷重元原始讀值／加速度（原有行為）。

### CSV 錄製
- 模擬模式沿用 `CsvRecorder`（`time_s,tick_ms,rpm,...`），支援回放。
- UART／CAN 模式使用 `DeviceCsvRecorder`（通用超集欄位），錄製硬體取樣；回放僅限模擬模式。