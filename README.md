# Object Detection Device Simulator

카메라·센서로 특정 객체(사람, 공 등)를 감지하는 **엣지 장치**와 통신하는 **데스크톱 시뮬레이터**입니다.
실제 장치가 없는 환경을 전제로, 장치를 흉내 내는 **에뮬레이터**와 장치를 제어·모니터링하는 **WPF 클라이언트**를 함께 구현했습니다.

> 상태: 제출 버전 (P0, P1 구현 완료 · P2 일부 구현)

---

## 1. 과제 해석과 전제 조건

과제는 통신 규격과 UI 스펙을 제공하지 않으므로, 아래와 같이 전제를 정의했습니다.

| 항목 | 정의한 전제 | 이유 |
|---|---|---|
| 장치 역할 | 장치가 직접 추론하고 **결과(메타데이터)만** 전송. 영상은 전송하지 않음 | 엣지 장치의 일반적인 구조. 대역폭과 범위를 줄이고, 영상이 장치 밖으로 나가지 않아 개인정보 측면에서도 유리 |
| 연결 방향 | 장치 = TCP 서버, 데스크톱 = TCP 클라이언트 | 장치가 고정 IP로 대기하고 PC가 접속하는 현장 구성이 일반적 |
| 전송 계층 | TCP | 감지 결과와 제어 명령은 순서와 신뢰성이 중요 |
| 메시지 형식 | 길이 헤더 + JSON | TCP는 메시지 경계가 없으므로 길이 헤더로 프레임을 구분. JSON은 사람이 읽고 디버깅하기 쉬움 |
| 좌표 | 0~1 정규화 좌표 | 장치 해상도와 화면 크기에 의존하지 않음 |
| 실제 장치 | 없음. 에뮬레이터로 대체 (별도 프로세스) | PC 한 대로 전체 흐름을 재현하고, 장치만 따로 끄고 켜서 재연결을 시험할 수 있어야 함 |

---

## 2. 구성

```
ObjectDetectionSimulator.slnx
 ├─ src/ODS.Core            프로토콜 모델, 프레임 인코더/디코더, 공용 타입
 ├─ src/ODS.Client          WPF 데스크톱 앱 (MVVM)
 ├─ src/ODS.DeviceEmulator  가짜 엣지 장치 (TCP 서버, 감지 결과 생성, 장애 주입)
 ├─ tests/ODS.Core.Tests    프레임 처리·메시지 파싱 단위 테스트 (xUnit, 49개)
 └─ run.cmd                 빌드 후 에뮬레이터와 클라이언트를 함께 실행
```

- **기술 스택**: .NET 10, WPF, MVVM (CommunityToolkit.Mvvm 8.4), System.Text.Json, xUnit
- **Core를 분리한 이유**: 클라이언트와 에뮬레이터가 **같은 프로토콜 코드**를 공유해야 규격이 어긋나지 않음

```mermaid
flowchart LR
  subgraph Client[ODS.Client - WPF]
    V[Views] --> VM[MainViewModel]
    VM --> S[DeviceConnectionService]
    S --> CS[ConnectionSession]
  end
  subgraph Core[ODS.Core]
    F[FrameCodec / FrameDecoder] --- M[Envelope / Payloads]
  end
  subgraph Emu[ODS.DeviceEmulator]
    G[DetectionGenerator] --> DS[DeviceSession]
    FI[FaultInjector] --> DS
    SV[DeviceServer] --> DS
  end
  CS <-- TCP: length + JSON --> DS
  CS --- Core
  DS --- Core
```

<details>
<summary>주요 파일</summary>

| 프로젝트 | 파일 | 역할 |
|---|---|---|
| Core | `Framing/FrameCodec.cs` | 4바이트 big-endian 길이 + 본문 인코딩 |
| Core | `Framing/FrameDecoder.cs` | 수신 바이트 누적, 조각 조립, 1 MB 초과 검출 |
| Core | `Protocol/Envelope.cs` | 공통 봉투 생성·파싱, payload 역직렬화 |
| Core | `Protocol/Payloads.cs` | 메시지별 payload, 값 범위 검증 |
| Client | `Services/DeviceConnectionService.cs` | 상태 전이, 핸드셰이크, 명령 ACK, Heartbeat, 재연결, 상태 복원 |
| Client | `Services/ConnectionSession.cs` | TCP 연결 하나 (송신 직렬화, 수신 루프, 마지막 수신 시각) |
| Client | `ViewModels/MainViewModel.cs` | 화면 상태·명령. WPF 타입에 의존하지 않음 |
| Client | `MainWindow.xaml` | 화면 레이아웃, 라이브 뷰 |
| Emulator | `DeviceSession.cs` | 클라이언트 연결 하나 처리, 주기 송신, 1회성 장애 |
| Emulator | `DetectionGenerator.cs` | 랜덤 모드 감지 결과 생성 |
| Emulator | `FaultInjector.cs` | 켜고 끄는 장애 상태 |

</details>

---

## 3. 통신 규격

### 3.1 프레임

```
+----------------------+---------------------------+
| Length (4 bytes)     | Body (UTF-8 JSON)         |
| uint32, big-endian   | Length 바이트             |
+----------------------+---------------------------+
```

- 최대 Body 크기: 1 MB. 초과 시 프로토콜 오류로 보고 연결 종료
- big-endian: 네트워크 바이트 순서 관례를 따름
- 모든 메시지는 공통 봉투(envelope)를 가짐

```json
{ "type": "DETECTION", "seq": 42, "ts": "2026-12-03T10:15:30.123Z", "payload": { } }
```

| 필드 | 설명 |
|---|---|
| type | 메시지 종류 |
| seq | 송신 측이 1씩 증가시키는 번호. 응답은 `refSeq`로 요청을 참조 |
| ts | 송신 시각 (UTC, ISO 8601, 밀리초 3자리, `Z` 접미사) |
| payload | 메시지별 내용. 없으면 `{}` |

필드 이름은 camelCase이며, payload의 필수 필드가 빠지거나 타입이 다르면 형식 오류로 처리합니다.

### 3.2 메시지 종류

| 방향 | type | payload 예시 | 설명 |
|---|---|---|---|
| C → D | HELLO | `{ "client": "ODS.Client", "protocol": 1 }` | 연결 직후 핸드셰이크 |
| D → C | HELLO_ACK | `{ "deviceId": "EDGE-01", "model": "SIM-CAM", "fw": "1.0.0", "protocol": 1, "classes": ["person","ball"] }` | 장치 정보 |
| C → D | START / STOP | `{}` | 감지 결과 스트리밍 시작/중지 |
| C → D | CONFIG | `{ "threshold": 0.5, "classes": ["person"], "fps": 10 }` | 감지 설정 변경 |
| D → C | ACK | `{ "refSeq": 7, "ok": true }` 또는 `{ "refSeq": 7, "ok": false, "error": "INVALID_FPS" }` | 명령 결과 |
| D → C | DETECTION | 아래 참고 | 프레임 단위 감지 결과 |
| D → C | STATUS | `{ "state": "STREAMING", "fps": 10.0 }` | 장치 상태 (핸드셰이크 이후 1초마다). state는 `IDLE` 또는 `STREAMING` |
| C → D | PING | `{}` | Heartbeat |
| D → C | PONG | `{ "refSeq": 120 }` | Heartbeat 응답 |
| D → C | ERROR | `{ "code": "SENSOR_FAULT", "message": "camera timeout" }` | 장치 측 오류 통보 |

DETECTION 예시:

```json
{
  "type": "DETECTION", "seq": 1024, "ts": "2026-12-03T10:15:30.123Z",
  "payload": {
    "frameId": 3051,
    "objects": [
      { "trackId": 7, "class": "person", "confidence": 0.93, "bbox": { "x": 0.12, "y": 0.20, "w": 0.18, "h": 0.55 } },
      { "trackId": 9, "class": "ball",   "confidence": 0.71, "bbox": { "x": 0.61, "y": 0.72, "w": 0.05, "h": 0.05 } }
    ]
  }
}
```

- bbox는 좌상단 (x, y)와 너비·높이 (w, h). 모두 0~1이며 `x + w ≤ 1`, `y + h ≤ 1`
- CONFIG 범위: `threshold` 0~1, `fps` 1~30, `classes`는 장치가 지원하는 클래스만

**오류 코드** (ACK.error, ERROR.code)

| 코드 | 의미 |
|---|---|
| `INVALID_FPS` | fps가 1~30 범위 밖 |
| `INVALID_THRESHOLD` | threshold가 0~1 범위 밖 |
| `UNKNOWN_CLASS` | 지원하지 않는 클래스 포함 |
| `INVALID_STATE` | 핸드셰이크 전에 명령 수신 |
| `BAD_REQUEST` | payload 형식 오류 |
| `SENSOR_FAULT` | 장치 센서 오류 (ERROR 메시지) |

### 3.3 시퀀스

```mermaid
sequenceDiagram
  participant C as Client
  participant D as Device
  C->>D: TCP connect
  C->>D: HELLO
  D-->>C: HELLO_ACK
  C->>D: CONFIG
  D-->>C: ACK
  C->>D: START
  D-->>C: ACK
  loop fps 주기
    D-->>C: DETECTION
  end
  loop 1초마다
    C->>D: PING
    D-->>C: PONG
    D-->>C: STATUS
  end
  C->>D: STOP
  D-->>C: ACK
```

### 3.4 타임아웃과 재연결

| 항목 | 값 | 동작 |
|---|---|---|
| 연결 시도 타임아웃 | 3초 | 실패 시 재연결 대기 |
| HELLO_ACK 대기 | 2초 | 미수신 시 연결 종료 후 재연결 |
| 명령 ACK 대기 | 2초 | 미수신 시 실패로 표시, 로그 기록. 늦게 도착한 ACK는 경고 로그만 남김 |
| Heartbeat | 1초 주기 PING | **3초 동안 어떤 데이터도** 수신하지 못하면 연결 끊김으로 판단 |
| 재연결 | 1, 2, 4, 8, 10초 (최대 10초) 지수 백오프 | 자동 재연결 옵션이 켜진 경우만. 연결에 성공하면 백오프 초기화. 재연결 후 마지막 CONFIG와 START 상태를 복원 |
| 상태 동기화 | STATUS 2회 연속 불일치 | 클라이언트의 Idle/Streaming이 장치 STATUS와 다르면 장치 기준으로 맞춤 (4장 참고) |

### 3.5 비정상 메시지 처리

| 상황 | 처리 |
|---|---|
| 알 수 없는 type | 경고 로그 후 무시 (하위 호환) |
| JSON 파싱 실패, 봉투 필드 누락 | 해당 프레임 폐기, 파싱 오류 카운트 증가, 연결 유지 |
| payload 필수 필드 누락·타입 오류 | 해당 프레임 폐기, 파싱 오류 카운트 증가 |
| Length가 최대값 초과 | 프레임 경계를 신뢰할 수 없으므로 연결 종료 후 재연결 |
| protocol 버전 불일치 | 오류 표시 후 연결 종료. 재연결해도 해결되지 않으므로 재시도하지 않음 |
| 값 범위 오류 (confidence > 1, bbox 범위 밖 등) | 해당 객체만 폐기, 경고 로그 |

예외도 두 종류로 나눴습니다. `ProtocolFormatException`은 프레임만 버리고 연결을 유지하고, `FrameTooLargeException`은 연결을 끊습니다.

---

## 4. 클라이언트 상태

```mermaid
stateDiagram-v2
  [*] --> Disconnected
  Disconnected --> Connecting: Connect
  Connecting --> Handshaking: TCP 연결됨
  Connecting --> Reconnecting: 실패
  Handshaking --> Idle: HELLO_ACK
  Handshaking --> Reconnecting: 타임아웃
  Idle --> Streaming: START ACK
  Streaming --> Idle: STOP ACK
  Streaming --> Idle: STATUS 불일치 2회
  Idle --> Streaming: STATUS 불일치 2회
  Idle --> Reconnecting: 연결 끊김
  Streaming --> Reconnecting: 연결 끊김 / Heartbeat 타임아웃
  Reconnecting --> Connecting: 백오프 대기 후
  Idle --> Disconnected: Disconnect
  Streaming --> Disconnected: Disconnect
  Reconnecting --> Disconnected: Disconnect
```

- 상태에 따라 버튼 활성화가 결정됨 (예: Streaming이 아니면 중지 비활성)
- 사용자가 직접 Disconnect하면 자동 재연결하지 않음
- **STATUS 동기화**: 응답 지연으로 STOP의 ACK가 타임아웃났지만 장치는 실제로 멈춘 경우, 클라이언트는 Streaming인데 데이터가 오지 않는 상태가 됩니다. 장치가 1초마다 보내는 STATUS를 기준으로 맞추며, STATUS와 ACK의 송신 순서가 잠깐 엇갈릴 수 있어 2회 연속 불일치일 때만 동기화합니다.

---

## 5. 화면 구성

![클라이언트 화면](docs/client.png)

| 영역 | 내용 |
|---|---|
| 연결 | IP, 포트, 연결/해제, 자동 재연결 토글, 현재 상태 (색상 표시) |
| 장치 정보 | deviceId, 모델, 펌웨어, 지원 클래스, 장치 STATUS, 마지막 ERROR |
| 제어 | 시작/중지, 신뢰도 임계값 슬라이더, 클래스 필터, FPS, 설정 적용 |
| 라이브 뷰 | 가상 프레임(16:9) 위에 bbox와 라벨(클래스, 신뢰도, trackId) 표시 |
| 감지 목록 | 최신 프레임의 객체 목록 (trackId, 클래스, 신뢰도, 좌표) |
| 통계 | 수신 FPS, 지연(최근/평균), 수신 프레임, 파싱 오류, 폐기 객체, 재연결 횟수, 클래스별 누적(고유 trackId) |
| 로그 | 시간, 레벨, 내용. 최소 레벨 필터, 자동 스크롤 |

**라이브 뷰 좌표 변환**: 1600×900 가상 캔버스에 그리고 Viewbox가 창 크기에 맞춰 확대·축소합니다. 창 크기가 바뀌어도 좌표를 다시 계산하지 않으며, ViewModel은 화면 크기를 알 필요가 없습니다.

**MVVM 구성**: `MainViewModel`은 WPF 타입을 참조하지 않고, 서비스 이벤트(백그라운드 스레드)를 `SynchronizationContext`로 UI 스레드에 넘깁니다. Service → ViewModel → View 조립은 `App.xaml.cs` 한 곳에서 합니다.

---

## 6. 에뮬레이터

- **랜덤 모드**: 객체 N개가 프레임마다 움직이고 가장자리에서 튕김. 일정 시간 뒤 사라지고 새 trackId로 다시 나타남. `--seed`로 같은 움직임을 재현
- **명령 처리**: CONFIG 값 검증 후 ACK, 핸드셰이크 전 명령은 `INVALID_STATE`로 거부
- **연결 관리**: 실제 장치처럼 클라이언트 하나만 상대. 새 클라이언트가 접속하면 기존 세션을 끊음

**실행 옵션**

| 옵션 | 기본값 | 설명 |
|---|---|---|
| `--host <ip>` | 127.0.0.1 | 대기 주소. 다른 PC에서 접속하려면 `0.0.0.0` |
| `--port <n>` | 5000 | 대기 포트 |
| `--objects <n>` | 4 | 가상 객체 수 (1~20) |
| `--seed <n>` | 없음 | 난수 시드 |
| `--device-id <id>` | EDGE-01 | 장치 ID |

**장애 주입** (에뮬레이터 콘솔 창에서 키 입력)

| 키 | 장애 | 종류 | 확인하려는 클라이언트 동작 |
|---|---|---|---|
| 1 | 응답 지연 (HELLO_ACK/ACK/PONG 3초) | 켜기/끄기 | 핸드셰이크 타임아웃, 명령 ACK 타임아웃, STATUS 동기화 |
| 2 | 장치 멈춤 (연결 유지, 모든 송신 중단) | 켜기/끄기 | Heartbeat 타임아웃, 재연결 |
| 3 | 조각 전송 (프레임을 3조각으로, 헤더 중간에서 분할) | 켜기/끄기 | 부분 수신 조립 |
| 4 | 잘못된 JSON 전송 | 1회 | 프레임 폐기, 오류 카운트, 연결 유지 |
| 5 | 값 범위 오류 객체가 섞인 DETECTION | 1회 | 해당 객체만 폐기 |
| 6 | 알 수 없는 type 전송 | 1회 | 경고 후 무시 |
| 7 | ERROR 메시지 전송 | 1회 | 오류 표시 |
| 8 | 비정상 Length (0xFFFFFFFF) 전송 | 1회 | 연결 종료 후 재연결 |
| 9 | 연결 강제 종료 (RST) | 1회 | 재연결과 상태 복원 |
| 0 / s / h / q | 장애 모두 해제 / 상태 보기 / 도움말 / 종료 | | |

**설계 초안과 달라진 점**

- "Heartbeat 무응답"을 **장치 멈춤**으로 바꿨습니다. 클라이언트는 어떤 데이터든 3초간 없을 때 끊김으로 판단하므로, PONG만 막으면 DETECTION·STATUS 때문에 끊김이 감지되지 않습니다. 실제 장치가 멈춘 상황(연결은 살아 있지만 아무것도 오지 않음)에 더 가깝습니다.
- 3.5의 처리 규칙을 직접 확인할 수 있도록 장애 5, 6번을 추가했습니다.

---

## 7. 구현 범위

| 우선순위 | 항목 | 상태 |
|---|---|---|
| P0 | 프레임 코덱, 핸드셰이크, START/STOP, DETECTION 수신과 목록 표시, 연결 상태 표시, 로그 | ✅ |
| P1 | Heartbeat와 자동 재연결, 비정상 메시지 처리, 라이브 뷰, 에뮬레이터 장애 주입 | ✅ |
| P2 | CONFIG 반영 | ✅ |
| P2 | 통계 | ✅ |
| P2 | 단위 테스트 확대 | 🟡 Core만 (49개) |
| P2 | 시나리오 모드, 로그 파일 저장 | ❌ (10장) |
| 추가 | STATUS 기반 상태 동기화, 장애 5·6번 | ✅ |

---

## 8. 실행 방법

**요구 사항**: Windows 10/11, [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0)

### 한 번에 실행

저장소 루트의 `run.cmd`를 더블클릭합니다. 빌드 후 에뮬레이터(콘솔 창)와 클라이언트(WPF 창)가 함께 뜹니다.
클라이언트에서 **연결 → 시작**을 누르면 됩니다.

### 직접 실행

```bash
dotnet build
dotnet test                                      # 단위 테스트

# 터미널 1: 에뮬레이터
dotnet run --project src/ODS.DeviceEmulator

# 터미널 2: 클라이언트
dotnet run --project src/ODS.Client
```

Visual Studio에서는 솔루션 속성 → 여러 시작 프로젝트에서 `ODS.DeviceEmulator`, `ODS.Client`를 시작으로 설정하고 F5를 누릅니다.

### 재연결 확인

에뮬레이터 창에서 `q`로 종료하면 클라이언트가 "재연결 대기"로 바뀌고 백오프 간격으로 재시도합니다. 에뮬레이터를 다시 실행하면 자동으로 연결되고, 마지막 설정과 스트리밍 상태가 복원됩니다.

---

## 9. 테스트

### 단위 테스트 (`tests/ODS.Core.Tests`, 49개 통과)

| 대상 | 내용 |
|---|---|
| FrameCodec / FrameDecoder | big-endian 헤더, 1바이트씩 조각 수신, 헤더 분할, 여러 프레임 동시 수신, 프레임 + 다음 프레임 일부, 길이 초과(0xFFFFFFFF 포함), 버퍼 확장·재사용 |
| Envelope | 왕복 직렬화, 필드 이름·ts 형식, README 예시 JSON 파싱, 알 수 없는 type, 잘못된 봉투 8종, payload 필수 필드 누락·타입 오류 |
| Payload 검증 | confidence·bbox 경계값, NaN, CONFIG fps·threshold·클래스 |

### 통합 시나리오 (에뮬레이터 + 클라이언트, 2026-12-02 수동 확인)

| # | 시나리오 | 방법 | 기대 결과 | 결과 |
|---|---|---|---|---|
| 1 | 연결 | 클라이언트 연결 | Idle, 장치 정보 표시 | ✅ |
| 2 | 시작 | 시작 | Streaming, 목록과 라이브 뷰 갱신, 수신 FPS ≈ 10 | ✅ |
| 3 | 설정 적용 | 임계값·클래스 변경 후 적용 | 조건에 맞는 객체만 표시 | ✅ |
| 4 | 에뮬레이터 종료 | 에뮬레이터 `q` | Reconnecting, 1→2→4→8초 백오프 | ✅ |
| 5 | 에뮬레이터 재시작 | 에뮬레이터 재실행 | 자동 재연결, 스트리밍 복원 | ✅ |
| 6 | 연결 강제 종료 | 키 9 | 재연결 후 CONFIG·START 복원 | ✅ |
| 7 | 장치 멈춤 | 키 2 | 3초 후 끊김 판단, 재연결 | ✅ |
| 8 | 응답 지연 중 재연결 | 키 1 + 키 2 | HELLO_ACK 2초 타임아웃, 백오프 재시도 | ✅ |
| 9 | 명령 ACK 타임아웃 | 키 1 후 중지 | ACK 타임아웃 → STATUS 동기화로 Idle, 늦은 ACK 경고 | ✅ |
| 10 | 조각난 프레임 | 키 3 | 정상 조립 후 표시 | ✅ |
| 11 | 잘못된 JSON | 키 4 | 프레임 폐기, 파싱 오류 증가, 연결 유지 | ✅ |
| 12 | 값 범위 오류 | 키 5 | 3개 중 2개만 폐기, 정상 1개 표시 | ✅ |
| 13 | 알 수 없는 type | 키 6 | 경고 후 무시 | ✅ |
| 14 | ERROR 메시지 | 키 7 | 장치 정보에 오류 표시 | ✅ |
| 15 | 비정상 Length | 키 8 | 연결 종료, 1초 후 재연결, 스트리밍 복원 | ✅ |

---

## 10. 미구현 사항과 한계

| 항목 | 내용 |
|---|---|
| 시나리오 모드 | JSON 타임라인 재생은 미구현. 대신 `--seed`로 같은 움직임을 재현할 수 있음 |
| 로그 파일 저장 | 미구현. 화면 로그는 최근 2,000줄까지 보관 |
| 클라이언트 자동화 테스트 | 연결 서비스·ViewModel 단위 테스트 없음. 9장의 수동 시나리오로 검증 |
| 다중 장치 | 클라이언트는 장치 1대, 에뮬레이터는 클라이언트 1개만 지원 |
| 설정 저장 | IP·포트·필터 등 앱 설정은 재시작하면 기본값으로 돌아감 |
| 지연 측정 | 장치 ts 기준이라 다른 PC에서 실행하면 두 기기의 시계 차이가 포함됨 |
| 보안 | TLS·인증 없음 (로컬 시뮬레이터 범위) |
| 라이브 뷰 라벨 | 화면 맨 위에 붙은 객체는 라벨이 일부 잘릴 수 있음 |

---

## 11. AI 활용

개발 과정의 AI 활용 내역은 [AI_WORKLOG.md](AI_WORKLOG.md)에 정리했습니다.
