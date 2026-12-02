# Object Detection Device Simulator

객체(사람, 공)를 감지하는 **엣지 장치**와 TCP로 통신하는 **WPF 데스크톱 시뮬레이터**입니다.
실제 장치 대신 동작하는 **에뮬레이터**를 함께 제공하므로, PC 한 대로 연결부터 장애 상황까지 재현할 수 있습니다.

![클라이언트 화면](docs/client.png)

| 항목 | 내용 |
|---|---|
| 기술 스택 | .NET 10, WPF, MVVM (CommunityToolkit.Mvvm), System.Text.Json, xUnit |
| 구현 범위 | P0·P1 전체, P2 일부 ([8장](#8-구현-범위와-한계)) |
| 테스트 | 단위 테스트 49개, 통합 시나리오 15개 ([7장](#7-테스트)) |

---

## 1. 실행 방법

**요구 사항**: Windows 10/11, [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0)

**한 번에 실행**: 저장소 루트의 `run.cmd`를 더블클릭 → 에뮬레이터(콘솔)와 클라이언트(WPF)가 함께 뜹니다. 클라이언트에서 **연결 → 시작**을 누르세요.

**직접 실행**

```bash
dotnet build
dotnet test                                    # 단위 테스트

dotnet run --project src/ODS.DeviceEmulator    # 터미널 1
dotnet run --project src/ODS.Client            # 터미널 2
```

**재연결 확인**: 에뮬레이터 창에서 `q`로 종료 → 클라이언트가 백오프 간격으로 재시도 → 에뮬레이터를 다시 실행하면 자동 연결되고 설정과 스트리밍 상태가 복원됩니다.

---

## 2. 전제 조건

과제에 통신 규격과 UI 스펙이 없어 다음과 같이 정의했습니다.

| 항목 | 정의 | 이유 |
|---|---|---|
| 장치 역할 | 장치가 추론하고 **결과(메타데이터)만** 전송 | 엣지 장치의 일반적인 구조. 대역폭이 작고 영상이 장치 밖으로 나가지 않음 |
| 연결 방향 | 장치 = TCP 서버, PC = TCP 클라이언트 | 고정 IP 장치에 PC가 접속하는 현장 구성이 일반적 |
| 전송 계층 | TCP | 명령과 감지 결과는 순서·신뢰성이 중요 |
| 메시지 형식 | 길이 헤더 + JSON | TCP에는 메시지 경계가 없음. JSON은 읽고 디버깅하기 쉬움 |
| 좌표 | 0~1 정규화 | 장치 해상도와 화면 크기에 무관 |
| 실제 장치 | 에뮬레이터(별도 프로세스)로 대체 | 장치만 따로 끄고 켜서 재연결을 시험할 수 있음 |

---

## 3. 구성

```
ObjectDetectionSimulator.slnx
 ├─ src/ODS.Core             프로토콜 모델, 프레임 코덱 (클라이언트·에뮬레이터 공유)
 ├─ src/ODS.Client           WPF 클라이언트 (MVVM)
 ├─ src/ODS.DeviceEmulator   가짜 엣지 장치 (TCP 서버, 감지 결과 생성, 장애 주입)
 ├─ tests/ODS.Core.Tests     단위 테스트
 └─ run.cmd                  빌드 후 두 프로그램 실행
```

```mermaid
flowchart LR
  subgraph Client[ODS.Client]
    V[MainWindow] --> VM[MainViewModel]
    VM --> S[DeviceConnectionService]
  end
  subgraph Core[ODS.Core]
    F[FrameCodec · FrameDecoder] --- M[Envelope · Payloads]
  end
  subgraph Emu[ODS.DeviceEmulator]
    G[DetectionGenerator] --> DS[DeviceSession]
    FI[FaultInjector] --> DS
  end
  S <-- TCP: length + JSON --> DS
  S --- Core
  DS --- Core
```

Core를 별도 프로젝트로 둔 이유는 클라이언트와 에뮬레이터가 **같은 프로토콜 코드**를 써야 규격이 어긋나지 않기 때문입니다.

---

## 4. 통신 규격

### 4.1 프레임과 봉투

```
+--------------------+--------------------+
| Length (4 bytes)   | Body (UTF-8 JSON)  |
| uint32, big-endian | Length 바이트      |
+--------------------+--------------------+
```

- Body 최대 1 MB. 초과하면 프레임 경계를 신뢰할 수 없으므로 연결 종료
- 모든 메시지는 공통 봉투를 가짐. 필드 이름은 camelCase

```json
{ "type": "DETECTION", "seq": 42, "ts": "2026-12-03T10:15:30.123Z", "payload": { } }
```

| 필드 | 설명 |
|---|---|
| type | 메시지 종류 |
| seq | 송신 측이 1씩 증가. 응답은 `refSeq`로 요청을 참조 |
| ts | 송신 시각 (UTC, ISO 8601, 밀리초) |
| payload | 메시지별 내용. 없으면 `{}` |

### 4.2 메시지

| 방향 | type | payload |
|---|---|---|
| C → D | HELLO | `{ "client": "ODS.Client", "protocol": 1 }` |
| D → C | HELLO_ACK | `{ "deviceId": "EDGE-01", "model": "SIM-CAM", "fw": "1.0.0", "protocol": 1, "classes": ["person","ball"] }` |
| C → D | START / STOP | `{}` |
| C → D | CONFIG | `{ "threshold": 0.5, "classes": ["person"], "fps": 10 }` |
| D → C | ACK | `{ "refSeq": 7, "ok": true }` / `{ "refSeq": 7, "ok": false, "error": "INVALID_FPS" }` |
| D → C | DETECTION | 아래 예시 |
| D → C | STATUS | `{ "state": "STREAMING", "fps": 10 }` — 1초마다, state는 `IDLE` / `STREAMING` |
| C → D | PING | `{}` |
| D → C | PONG | `{ "refSeq": 120 }` |
| D → C | ERROR | `{ "code": "SENSOR_FAULT", "message": "camera timeout" }` |

```json
{
  "type": "DETECTION", "seq": 1024, "ts": "2026-12-03T10:15:30.123Z",
  "payload": {
    "frameId": 3051,
    "objects": [
      { "trackId": 7, "class": "person", "confidence": 0.93, "bbox": { "x": 0.12, "y": 0.20, "w": 0.18, "h": 0.55 } }
    ]
  }
}
```

- bbox: 좌상단 (x, y)와 크기 (w, h). 모두 0~1, `x + w ≤ 1`, `y + h ≤ 1`
- CONFIG 범위: threshold 0~1, fps 1~30, classes는 장치 지원 클래스만
- 오류 코드: `INVALID_FPS`, `INVALID_THRESHOLD`, `UNKNOWN_CLASS`, `INVALID_STATE`(핸드셰이크 전 명령), `BAD_REQUEST`, `SENSOR_FAULT`

### 4.3 시퀀스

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
    D-->>C: PONG · STATUS
  end
  C->>D: STOP
  D-->>C: ACK
```

### 4.4 타임아웃과 재연결

| 항목 | 값 | 동작 |
|---|---|---|
| 연결 시도 | 3초 | 실패 시 재연결 대기 |
| HELLO_ACK 대기 | 2초 | 미수신 시 연결 종료 후 재연결 |
| 명령 ACK 대기 | 2초 | 미수신 시 실패 처리. 늦게 온 ACK는 경고 로그만 |
| Heartbeat | 1초마다 PING | 3초 동안 **어떤 데이터도** 없으면 끊김으로 판단 |
| 재연결 | 1 → 2 → 4 → 8 → 10초 | 자동 재연결 옵션이 켜진 경우. 성공하면 마지막 CONFIG·START 복원 |

### 4.5 비정상 메시지

| 상황 | 처리 |
|---|---|
| JSON 파싱 실패, 봉투·payload 형식 오류 | 프레임 폐기, 파싱 오류 카운트 증가, **연결 유지** |
| 값 범위 오류 (confidence > 1 등) | 해당 객체만 폐기 |
| 알 수 없는 type | 경고 후 무시 (하위 호환) |
| Length 최대값 초과 | **연결 종료** 후 재연결 |
| protocol 버전 불일치 | 오류 표시 후 연결 종료, 재시도하지 않음 |

---

## 5. 클라이언트

### 5.1 상태

```mermaid
stateDiagram-v2
  [*] --> Disconnected
  Disconnected --> Connecting: 연결
  Connecting --> Handshaking: TCP 연결됨
  Connecting --> Reconnecting: 실패
  Handshaking --> Idle: HELLO_ACK
  Handshaking --> Reconnecting: 타임아웃
  Idle --> Streaming: START ACK / STATUS 동기화
  Streaming --> Idle: STOP ACK / STATUS 동기화
  Idle --> Reconnecting: 연결 끊김
  Streaming --> Reconnecting: 연결 끊김 / Heartbeat 타임아웃
  Reconnecting --> Connecting: 백오프 후
  Idle --> Disconnected: 해제
  Streaming --> Disconnected: 해제
  Reconnecting --> Disconnected: 해제
```

버튼 활성화는 상태로 결정되며(예: Streaming이 아니면 중지 비활성), 사용자가 직접 해제하면 자동 재연결하지 않습니다.

### 5.2 화면

| 영역 | 내용 |
|---|---|
| 연결 | IP, 포트, 연결/해제, 자동 재연결, 상태(색상) |
| 장치 정보 | deviceId, 모델, 펌웨어, 지원 클래스, STATUS, 마지막 ERROR |
| 제어 | 시작/중지, 신뢰도 임계값, 클래스 필터, FPS, 설정 적용 |
| 라이브 뷰 | 16:9 가상 프레임에 bbox와 라벨(클래스, 신뢰도, trackId) |
| 감지 목록 | 최신 프레임 객체 (trackId, 클래스, 신뢰도, 좌표) |
| 통계 | 수신 FPS, 지연, 수신 프레임, 파싱 오류, 폐기 객체, 재연결 횟수, 클래스별 누적 |
| 로그 | 시간, 레벨, 내용. 최소 레벨 필터 |

### 5.3 주요 설계 판단

| 주제 | 결정 | 이유 |
|---|---|---|
| Heartbeat 판단 | PONG이 아니라 **모든 수신 데이터** 기준 | DETECTION·STATUS가 오고 있다면 장치는 살아 있음 |
| 예외 구분 | `ProtocolFormatException` / `FrameTooLargeException` | 앞은 프레임만 버리면 되고, 뒤는 이후 데이터 경계를 믿을 수 없어 연결을 끊어야 함 |
| 상태 동기화 | STATUS가 **2회 연속** 다르면 장치 기준으로 맞춤 | STOP의 ACK가 타임아웃났지만 장치는 실제로 멈춘 경우를 복구. 1회는 송신 순서 차이일 수 있어 무시 |
| 라이브 뷰 좌표 | 1600×900 가상 캔버스 + Viewbox | 창 크기가 바뀌어도 좌표 재계산이 없고, ViewModel이 화면 크기를 몰라도 됨 |
| MVVM | ViewModel에 WPF 타입 없음 | 서비스 이벤트는 `SynchronizationContext`로 UI 스레드에 전달. 조립은 `App.xaml.cs` 한 곳 |

---

## 6. 에뮬레이터

객체가 움직이며 가장자리에서 튕기고, 일정 시간 뒤 새 trackId로 다시 나타나는 **랜덤 모드**로 감지 결과를 생성합니다. 실제 장치처럼 클라이언트 하나만 받으며, 새 접속이 오면 기존 세션을 끊습니다.

![에뮬레이터 화면](docs/emulator.png)

**옵션**: `--host`(기본 127.0.0.1, 외부 접속은 0.0.0.0) · `--port`(5000) · `--objects`(4) · `--seed`(움직임 재현) · `--device-id`(EDGE-01)

**장애 주입** — 에뮬레이터 콘솔 창에서 키 입력

| 키 | 장애 | 확인하는 클라이언트 동작 |
|---|---|---|
| 1 | 응답 지연: HELLO_ACK·ACK·PONG을 3초 늦게 (켜기/끄기) | 핸드셰이크·명령 타임아웃, 상태 동기화 |
| 2 | 장치 멈춤: 연결은 유지, 모든 송신 중단 (켜기/끄기) | Heartbeat 타임아웃, 재연결 |
| 3 | 조각 전송: 프레임을 3조각으로 (켜기/끄기) | 부분 수신 조립 |
| 4 | 잘못된 JSON | 프레임 폐기, 연결 유지 |
| 5 | 값 범위 오류 객체가 섞인 DETECTION | 해당 객체만 폐기 |
| 6 | 알 수 없는 type | 경고 후 무시 |
| 7 | ERROR 메시지 | 오류 표시 |
| 8 | 비정상 Length (0xFFFFFFFF) | 연결 종료 후 재연결 |
| 9 | 연결 강제 종료 (RST) | 재연결과 상태 복원 |

`0` 장애 해제 · `s` 상태 · `h` 도움말 · `q` 종료

> 설계 초안의 "Heartbeat 무응답"은 **장치 멈춤**으로 바꿨습니다. PONG만 막으면 DETECTION·STATUS 때문에 끊김이 감지되지 않고, 실제 장치가 멈춘 상황에도 이쪽이 더 가깝습니다.

---

## 7. 테스트

### 단위 테스트 (49개)

| 대상 | 내용 |
|---|---|
| 프레임 코덱 | big-endian 헤더, 1바이트 단위 조각 수신, 헤더 분할, 여러 프레임 동시 수신, 길이 초과, 버퍼 확장 |
| 봉투 | 직렬화 왕복, 필드 이름·ts 형식, 잘못된 봉투 8종, payload 필수 필드 누락 |
| 값 검증 | confidence·bbox 경계값, CONFIG 범위·클래스 |

### 통합 시나리오 (2026-12-02, 수동)

| # | 시나리오 | 방법 | 기대 결과 | 결과 |
|---|---|---|---|---|
| 1 | 연결 | 연결 | Idle, 장치 정보 표시 | ✅ |
| 2 | 스트리밍 | 시작 | 목록·라이브 뷰 갱신, 약 10 fps | ✅ |
| 3 | 설정 | 임계값·클래스 변경 후 적용 | 조건에 맞는 객체만 표시 | ✅ |
| 4 | 장치 종료 | 에뮬레이터 `q` | Reconnecting, 1→2→4→8초 백오프 | ✅ |
| 5 | 장치 재시작 | 에뮬레이터 재실행 | 자동 재연결, 스트리밍 복원 | ✅ |
| 6 | 강제 종료 | 키 9 | 재연결 후 CONFIG·START 복원 | ✅ |
| 7 | 장치 멈춤 | 키 2 | 3초 후 끊김 판단, 재연결 | ✅ |
| 8 | 핸드셰이크 지연 | 키 1 + 재연결 | HELLO_ACK 타임아웃, 백오프 재시도 | ✅ |
| 9 | 명령 ACK 지연 | 키 1 후 중지 | ACK 타임아웃 → STATUS 동기화로 Idle | ✅ |
| 10 | 조각 프레임 | 키 3 | 정상 조립·표시 | ✅ |
| 11 | 잘못된 JSON | 키 4 | 파싱 오류 증가, 연결 유지 | ✅ |
| 12 | 값 범위 오류 | 키 5 | 3개 중 2개만 폐기 | ✅ |
| 13 | 알 수 없는 type | 키 6 | 경고 후 무시 | ✅ |
| 14 | 장치 ERROR | 키 7 | 장치 정보에 오류 표시 | ✅ |
| 15 | 비정상 Length | 키 8 | 연결 종료, 재연결, 스트리밍 복원 | ✅ |

---

## 8. 구현 범위와 한계

| 우선순위 | 항목 | 상태 |
|---|---|---|
| P0 | 프레임 코덱, 핸드셰이크, START/STOP, 감지 목록, 연결 상태, 로그 | ✅ |
| P1 | Heartbeat·자동 재연결, 비정상 메시지 처리, 라이브 뷰, 장애 주입 | ✅ |
| P2 | CONFIG 반영, 통계 | ✅ |
| P2 | 단위 테스트 확대 | 🟡 Core만 |
| P2 | 시나리오 모드, 로그 파일 저장 | ❌ |

**미구현·한계**

- **시나리오 모드**: JSON 타임라인 재생은 없음. `--seed`로 같은 움직임은 재현 가능
- **로그 파일 저장**: 없음. 화면 로그는 최근 2,000줄 보관
- **클라이언트 자동화 테스트**: 연결 서비스·ViewModel은 7장의 수동 시나리오로 검증
- **다중 장치**: 클라이언트는 장치 1대, 에뮬레이터는 클라이언트 1개만 지원
- **설정 저장**: IP·필터 등은 재시작 시 기본값
- **지연 측정**: 장치 ts 기준이라 다른 PC에서는 시계 차이가 포함됨
- **보안**: TLS·인증 없음
- **라벨**: 화면 맨 위에 붙은 객체는 라벨이 일부 잘릴 수 있음

---

## 9. AI 활용

[AI_WORKLOG.md](AI_WORKLOG.md)에 정리했습니다.
