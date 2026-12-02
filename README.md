# Object Detection Device Simulator

카메라·센서로 특정 객체(사람, 공 등)를 감지하는 **엣지 장치**와 통신하는 **데스크톱 시뮬레이터**입니다.
실제 장치가 없는 환경을 전제로, 장치를 흉내 내는 **에뮬레이터**와 장치를 제어·모니터링하는 **WPF 클라이언트**를 함께 구현합니다.

> 상태: 설계 초안 (구현 진행에 따라 갱신)

---

## 1. 과제 해석과 전제 조건

과제는 통신 규격과 UI 스펙을 제공하지 않으므로, 아래와 같이 전제를 정의했습니다.

| 항목 | 정의한 전제 | 이유 |
|---|---|---|
| 장치 역할 | 장치가 직접 추론하고 **결과(메타데이터)만** 전송. 영상은 전송하지 않음 | 엣지 장치의 일반적인 구조. 대역폭과 범위를 줄임 |
| 연결 방향 | 장치 = TCP 서버, 데스크톱 = TCP 클라이언트 | 장치가 고정 IP로 대기하고 PC가 접속하는 현장 구성이 일반적 |
| 전송 계층 | TCP | 감지 결과와 제어 명령은 순서와 신뢰성이 중요 |
| 메시지 형식 | 길이 헤더 + JSON | TCP는 메시지 경계가 없으므로 길이 헤더로 프레임을 구분. JSON은 사람이 읽고 디버깅하기 쉬움 |
| 좌표 | 0~1 정규화 좌표 | 장치 해상도와 화면 크기에 의존하지 않음 |
| 실제 장치 | 없음. 에뮬레이터로 대체 | 평가 환경에서 PC 한 대로 전체 흐름을 재현할 수 있어야 함 |

---

## 2. 구성

```
ObjectDetectionSimulator.sln
 ├─ src/ODS.Core            프로토콜 모델, 프레임 인코더/디코더, 공용 타입
 ├─ src/ODS.Client          WPF 데스크톱 앱 (MVVM)
 ├─ src/ODS.DeviceEmulator  가짜 엣지 장치 (TCP 서버, 감지 결과 생성, 장애 주입)
 └─ tests/ODS.Core.Tests    프레임 처리·메시지 파싱 단위 테스트
```

- **기술 스택**: .NET 10, WPF, MVVM (CommunityToolkit.Mvvm), System.Text.Json
- Core를 분리한 이유: 클라이언트와 에뮬레이터가 **같은 프로토콜 코드**를 공유해야 규격이 어긋나지 않음

```mermaid
flowchart LR
  subgraph Client[ODS.Client - WPF]
    V[Views] --> VM[ViewModels]
    VM --> S[DeviceConnectionService]
  end
  subgraph Core[ODS.Core]
    F[FrameCodec] --- M[Message Models]
  end
  subgraph Emu[ODS.DeviceEmulator]
    G[Detection Generator] --> SV[TCP Server]
    FI[Fault Injector] --> SV
  end
  S <-- TCP: length + JSON --> SV
  S --- Core
  SV --- Core
```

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
- 모든 메시지는 공통 봉투(envelope)를 가짐

```json
{ "type": "DETECTION", "seq": 42, "ts": "2026-12-03T10:15:30.123Z", "payload": { } }
```

| 필드 | 설명 |
|---|---|
| type | 메시지 종류 |
| seq | 송신 측이 1씩 증가시키는 번호. 응답은 `refSeq`로 요청을 참조 |
| ts | 송신 시각 (UTC, ISO 8601) |
| payload | 메시지별 내용 |

### 3.2 메시지 종류

| 방향 | type | payload 예시 | 설명 |
|---|---|---|---|
| C → D | HELLO | `{ "client": "ODS.Client", "protocol": 1 }` | 연결 직후 핸드셰이크 |
| D → C | HELLO_ACK | `{ "deviceId": "EDGE-01", "model": "SIM-CAM", "fw": "1.0.0", "protocol": 1, "classes": ["person","ball"] }` | 장치 정보 |
| C → D | START / STOP | `{}` | 감지 결과 스트리밍 시작/중지 |
| C → D | CONFIG | `{ "threshold": 0.5, "classes": ["person"], "fps": 10 }` | 감지 설정 변경 |
| D → C | ACK | `{ "refSeq": 7, "ok": true }` 또는 `{ "refSeq": 7, "ok": false, "error": "INVALID_FPS" }` | 명령 결과 |
| D → C | DETECTION | 아래 참고 | 프레임 단위 감지 결과 |
| D → C | STATUS | `{ "state": "STREAMING", "fps": 10.0 }` | 장치 상태 (주기적) |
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
  end
  C->>D: STOP
  D-->>C: ACK
```

### 3.4 타임아웃과 재연결

| 항목 | 값 | 동작 |
|---|---|---|
| 연결 시도 타임아웃 | 3초 | 실패 시 재연결 대기 |
| HELLO_ACK 대기 | 2초 | 미수신 시 연결 종료 후 재연결 |
| 명령 ACK 대기 | 2초 | 미수신 시 실패로 표시, 로그 기록 |
| Heartbeat | 1초 주기 PING | 3초 동안 어떤 메시지도 수신하지 못하면 연결 끊김으로 판단 |
| 재연결 | 1, 2, 4, 8초 (최대 10초) 지수 백오프 | 자동 재연결 옵션이 켜진 경우만. 재연결 성공 시 마지막 CONFIG와 START 상태를 복원 |

### 3.5 비정상 메시지 처리

| 상황 | 처리 |
|---|---|
| 알 수 없는 type | 경고 로그 후 무시 (하위 호환) |
| JSON 파싱 실패 | 해당 프레임 폐기, 오류 카운트 증가 |
| Length가 최대값 초과 | 프레임 경계를 신뢰할 수 없으므로 연결 종료 후 재연결 |
| protocol 버전 불일치 | 오류 표시 후 연결 종료 |
| 값 범위 오류 (confidence > 1 등) | 해당 객체만 폐기, 경고 로그 |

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
  Idle --> Reconnecting: 연결 끊김
  Streaming --> Reconnecting: 연결 끊김 / Heartbeat 타임아웃
  Reconnecting --> Connecting: 백오프 대기 후
  Idle --> Disconnected: Disconnect
  Streaming --> Disconnected: Disconnect
  Reconnecting --> Disconnected: Disconnect
```

- 상태에 따라 버튼 활성화가 결정됨 (예: Streaming이 아니면 STOP 비활성)
- 사용자가 직접 Disconnect하면 자동 재연결하지 않음

---

## 5. 화면 구성

| 영역 | 내용 |
|---|---|
| 연결 | IP, 포트, 연결/해제, 자동 재연결 토글, 현재 상태 표시 |
| 장치 정보 | deviceId, 모델, 펌웨어, 지원 클래스 |
| 제어 | 시작/중지, 신뢰도 임계값 슬라이더, 클래스 필터, FPS 설정 |
| 라이브 뷰 | 가상 프레임(16:9) 위에 bbox와 라벨, 신뢰도 표시 |
| 감지 목록 | 최신 프레임의 객체 목록 (trackId, 클래스, 신뢰도, 좌표) |
| 통계 | 수신 FPS, 지연(ts 기준), 클래스별 누적 수, 파싱 오류 수, 재연결 횟수 |
| 로그 | 시간, 레벨, 내용. 레벨 필터, 파일 저장 |

---

## 6. 에뮬레이터

- **랜덤 모드**: 객체 N개가 프레임마다 조금씩 이동하며 감지 결과 생성
- **시나리오 모드**: JSON 파일의 타임라인대로 재생 (테스트 재현용)
- **장애 주입**

| 장애 | 확인하려는 클라이언트 동작 |
|---|---|
| 응답 지연 (ACK/PONG 지연) | 명령 타임아웃, Heartbeat 타임아웃 |
| Heartbeat 무응답 | 연결 끊김 판단과 재연결 |
| 잘못된 JSON 전송 | 프레임 폐기, 오류 카운트 |
| 프레임을 여러 조각으로 나눠 전송 | 부분 수신 조립 |
| 비정상 Length 전송 | 연결 종료 후 재연결 |
| 갑작스러운 연결 종료 | 재연결과 상태 복원 |
| ERROR 메시지 전송 | 오류 표시 |

---

## 7. 구현 우선순위

| 우선순위 | 항목 |
|---|---|
| P0 (필수) | 프레임 코덱, 핸드셰이크, START/STOP, DETECTION 수신과 목록 표시, 연결 상태 표시, 로그 |
| P1 (중요) | Heartbeat와 자동 재연결, 비정상 메시지 처리, 라이브 뷰, 에뮬레이터 장애 주입 |
| P2 (여유 시) | CONFIG 반영, 통계, 시나리오 모드, 로그 파일 저장, 단위 테스트 확대 |

이번 제출 범위는 **P0과 P1**입니다. 권장 작업 시간(약 8시간) 안에서 통신 안정성과 오류 처리를 우선했고, P2 항목은 미구현 사항에 정리합니다.

---

## 8. 실행 방법

> 구현 후 작성

```
# 1. 에뮬레이터 실행
# 2. 클라이언트 실행 후 127.0.0.1:5000 접속
```

---

## 9. 테스트 시나리오

| # | 시나리오 | 기대 결과 | 결과 |
|---|---|---|---|
| 1 | 에뮬레이터 실행 후 연결 | Idle, 장치 정보 표시 | |
| 2 | 시작 | Streaming, 목록과 라이브 뷰 갱신 | |
| 3 | 에뮬레이터 강제 종료 | Reconnecting, 백오프 재시도 | |
| 4 | 에뮬레이터 재시작 | 자동 재연결, Streaming 복원 | |
| 5 | 잘못된 JSON 주입 | 프레임 폐기, 오류 카운트 증가, 연결 유지 | |
| 6 | 조각난 프레임 주입 | 정상 조립 후 표시 | |
| 7 | Heartbeat 무응답 주입 | 3초 후 끊김 판단, 재연결 | |

---

## 10. 미구현 사항

> 구현 종료 후 작성

---

## 11. AI 활용

개발 과정의 AI 활용 내역은 [AI_WORKLOG.md](AI_WORKLOG.md)에 정리했습니다.
