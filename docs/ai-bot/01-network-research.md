# AI 봇 코옵 모드 - 1단계 조사 노트 (네트워크 구조)

목표: 호스트 네트워크 계층에 "가짜 피어(루프백)"를 넣어 코옵 빈자리를 AI 봇으로 채운다.
게임 로직은 건드리지 않고, 게임이 봇을 평범한 원격 플레이어로 인식하게 만드는 것이 핵심.

> **출처 표기**
> - [LAN] kmyuhkyuk/SlayTheSpire2.LAN.Multiplayer 소스 (Harmony 패치 대상이라 시그니처가 실제 게임과 일치)
> - [RMP] zuiter/sts2-RMP-Mods (Remove Multiplayer Player Limit) 소스
> - [BaseLib] Alchyr/BaseLib-StS2 소스
> - [MM] 이 저장소(sts2_matchmaker)의 기존 코드/TODO.md (이전 sts2.dll 디컴파일 기반)
> - **[검증 필요]** = 공개 소스만으로는 확정 못 함. sts2.dll 디컴파일로 확인할 항목
>
> 디컴파일한 게임 코드 자체는 이 문서와 저장소에 넣지 않는다 (`reference/`는 gitignore 대상).

---

## 1. 계층 구조 (지금까지 확인된 것)

```
[게임 로직]  RunManager / CombatManager / 각종 *Synchronizer / Lobby(StartRunLobby, RunLobby, LoadRunLobby)
     │  INetGameService.SendMessage / RegisterMessageHandler<T>
[서비스 계층] NetHostGameService / NetClientGameService   (MegaCrit.Sts2.Core.Multiplayer)
     │  NetMessageBus + MessageTypes (메시지 타입 ID 테이블, 직렬화/분배)
     │  INetHostHandler / INetClientHandler 콜백
[전송 계층]  NetHostGameService.NetHost = SteamHost | ENetHost   (...Multiplayer.Transport.Steam / .ENet)
```

### 서비스 계층
- `NetHostGameService`
  - `StartSteamHost(..., int maxClients)`, `StartENetHost(ushort port, int maxClients)` [RMP][LAN]
  - `NetHost` 프로퍼티: 실제 전송 객체. Steam이면 `SteamHost`(`LobbyId` 프로퍼티 있음) [RMP]
  - `OnPeerConnected(ulong peerId)` public. 전송 계층이 새 피어를 알릴 때 호출됨 [MM][LAN]
  - `DisconnectClient(ulong peerId, NetError, bool now)`, `GetRawLobbyIdentifier()` [MM]
- `INetGameService` 공통 [LAN][RMP]
  - `Type` (`NetGameType`: None/Singleplayer/Host/Client/Replay), `Platform` (`PlatformType`: Steam/None), `NetId`
  - `SendMessage(msg)` (전체), `SendMessage(msg, peerId)` (특정 피어)
  - `RegisterMessageHandler<T>(Action<T, ulong senderId>)` / `UnregisterMessageHandler<T>`

### 메시지
- `INetMessage`: `ShouldBroadcast`, `Mode` (`NetTransferMode.Reliable` 등), `LogLevel`,
  `Serialize(PacketWriter)`, `Deserialize(PacketReader)` [LAN][RMP]
  - `ShouldBroadcast == true`이면 **호스트가 받은 메시지를 다른 클라이언트에게 중계**하는 스타 구조로 보임
    **[검증 필요: NetHostGameService 수신 경로에서 relay 로직 확인]**
- `MessageTypes._cache` (`_idToType` 리스트 = 인덱스가 곧 ID, `_typeToId` 딕셔너리), `MessageTypes.Initialize()`
  (v0.107.1+), `TryGetMessageType(int id, out Type)`. ID는 byte 크기 [BaseLib]
- **모드 어셈블리의 `INetMessage` 구현체도 `ReflectionHelper.GetSubtypesInMods<INetMessage>()`로 자동 등록**되어
  ID 테이블에 끼어든다 [RMP][BaseLib]. 게임 액션(`INetAction`)도 `ActionTypes`(`NetTypeCache<INetAction>`)로 똑같이
  자동 등록 [RMP]. → 모드에 메시지/액션 타입을 하나라도 정의하면 바닐라 클라이언트와 ID가 어긋날 수 있음
  (BaseLib은 이를 피하려고 자기 래퍼를 테이블에서 빼서 128번 이후 ID로 옮기는 패치까지 함)
- 직렬화: `PacketWriter` / `PacketReader` (비트 단위). `WriteInt(value, bits)`, `WriteList(list, lengthBits)` 등 [RMP][LAN]

### 게임 액션 (플레이어 행동)
- `GameAction` (`OwnerId`, `ActionType: GameActionType`, `ExecuteAction()`, `ToNetAction()`) ↔
  `INetAction.ToGameAction(Player)` [RMP]
- 흐름(추정): 클라이언트가 INetAction을 호스트에 보냄 → 호스트가 GameAction으로 변환해 실행 큐에 넣고 전체에 브로드캐스트
  **[검증 필요: 액션 큐/요청 메시지 이름, 카드 사용·턴 종료가 액션인지 별도 메시지인지]**

### 전송 계층 (ENet 기준, Steam도 같은 인터페이스일 것으로 추정)
- `ENetHost` [LAN]
  - `StartHost(ushort port, int maxClients)`
  - 필드 `_handler: INetHostHandler`, `_connectedPeers`, `_receivedHandshakes`, 프로퍼티 `ConnectedPeerIds`
  - `DoClientHandshake(peer)`: 클라이언트가 보낸 netId로 핸드셰이크 → 성공 시 `_connectedPeers.Add(...)` 후
    **`handler.OnPeerConnected(netId)`** 호출. 즉 "피어 접속"은 전송 계층이 netId 하나로 서비스 계층에 알리는 구조
- `ENetClient`: `ConnectToHost(netId, ip, port, ct)`, `HandleMessageReceived(ENetServiceData)`,
  `_handler: INetClientHandler` (`OnConnectedToHost()`) [LAN]
- 게임에 원래 ENet 개발용 경로가 있음: 테스트 netId가 호스트 1, 클라이언트 1000/2000/3000 [LAN]
- **[검증 필요]** `INetHostHandler`의 나머지 멤버 (패킷 수신 콜백 이름/시그니처, 피어 끊김 콜백),
  `NetHost` 추상 타입의 송신 메서드 (특정 피어 전송 / 브로드캐스트), `SteamHost`의 피어 ID = SteamID인지

### 로비
- `StartRunLobby(GameMode, INetGameService, IStartRunLobbyListener, int maxPlayers)`
  - `OnConnectedToClientAsHost`, `HandleClientLobbyJoinRequestMessage`, `MaxPlayers` [RMP]
- `RunLobby(GameMode, INetGameService, IRunLobbyListener, IPlayerCollection, IEnumerable<ulong>)`, `ConnectedPlayerIds` [LAN]
- `LoadRunLobby(INetGameService, ILoadRunLobbyListener, SerializableRun)` [LAN]
- 메시지 [LAN][RMP]
  - `ClientLobbyJoinResponseMessage { playersInLobby, dailyTime, seed, ascension, modifiers }`
  - `LobbyBeginRunMessage { playersInLobby, seed, modifiers, act1 }`
  - `LobbyPlayer { id, slotId(2비트), character, unlockState, maxMultiplayerAscensionUnlocked, isReady }`
    (베타에서는 이름이 `StartRunLobbyPlayer` [MM]). 로비 리스트 길이는 3비트
- `JoinFlow.AttemptJoin / AttemptLoadJoin / AttemptRejoin` → 각각 `ClientLobbyJoinResponseMessage` /
  `ClientLoadJoinResponseMessage` / `ClientRejoinResponseMessage` [LAN]

### 런 진행 중 "모두 기다리기" 지점 (봇이 응답 안 하면 게임이 멈추는 곳)
- `CombatStateSynchronizer.WaitForSync`: 전투 전 **모든 클라이언트의 `SerializablePlayer` 동기화 메시지를 기다림**.
  호스트는 `SyncRngMessage { rng, sharedRelicGrabBag }`를 보냄. `runLobby.ConnectedPlayerIds`에 없는 플레이어는 건너뜀 [LAN]
- `ChecksumTracker`: 전투/이벤트/휴식처 뒤마다 체크섬 비교, 어긋나면 `StateDivergence`로 그 클라이언트만 끊음 [MM]
- `RunManager.Instance.TreasureRoomRelicSynchronizer.OnPicked(player, index)`: 보물방 유물 선택 [RMP]
- **[검증 필요]** 맵 투표, 카드 보상, 이벤트 선택, 휴식처, 상점, 고대(Neow 류) 선택, 턴 종료 대기 등 나머지 전부.
  `ConnectedPlayerIds`를 참조하는 곳을 grep하면 "끊긴 플레이어는 건너뛰는 대기 지점" 목록이 거의 그대로 나올 것

---

## 2. 가짜 피어를 넣을 위치 (후보)

| 위치 | 방법 | 장점 | 단점 |
|---|---|---|---|
| **A. 전송 계층** (`NetHost` 구현체) | `handler.OnPeerConnected(botId)`로 접속을 흉내내고, 봇이 보낼 바이트를 패킷 수신 콜백으로 주입. 봇 앞으로 가는 송신은 가로채서 봇에게 전달 | 로비 검증·중계·액션 큐 등 호스트 쪽 로직을 전부 그대로 탐. 다른 클라이언트에겐 호스트가 중계한 평범한 메시지로 보임 | 봇이 받은 바이트를 게임 직렬화기로 다시 풀어야 함. 피어 목록(`ConnectedPeerIds`)과 송신 경로를 정확히 맞춰야 함 |
| B. 서비스 계층 (`NetHostGameService`) | 메시지 객체 단위로 주입/가로채기 | 직렬화를 안 거쳐 단순 | 중계·피어 관리를 우회하게 될 수 있어 다른 클라이언트에 전파가 안 될 위험 |

→ **A를 1순위로 검토**. 단 Steam 전송(`SteamHost`)과 ENet 전송이 공통 추상 타입을 쓰는지,
그리고 그 추상 타입에서 "특정 피어에게 송신"을 한 곳에서 가로챌 수 있는지 디컴파일로 확인해야 함.

봇의 "클라이언트 상태"는 별도로 시뮬레이션하지 않는다. 결정론 시뮬레이션이라 **호스트의 RunState 안에 봇 플레이어가
이미 똑같이 존재**하므로, 봇이 보내야 할 동기화 데이터(`SerializablePlayer`, 체크섬 등)는 호스트 상태에서 그대로
만들어 보내면 된다 (호스트와 어긋날 수가 없음). **[검증 필요: 체크섬을 클라이언트가 계산해 보내는 구조인지]**

### 봇 피어 ID
- Steam 전송에서는 피어 ID = SteamID로 추정. 다른 참가자 화면에서 이름/아바타 조회가 실패할 것 (표시 문제만)
- 실제 SteamID와 겹치지 않는 값을 골라야 하고, 세이브(`SerializableRun`)에도 이 ID가 그대로 남음
  → "세이브로 호스트" 재개 시 봇이 같은 ID로 자동 재접속해야 함

---

## 3. 다른 참가자도 모드가 필요한가

바닐라 클라이언트가 그대로 들어오려면 아래를 **모두** 지켜야 함:

1. **`INetMessage` / `INetAction` 타입을 모드에 하나도 정의하지 않는다.** 정의하면 메시지/액션 ID 테이블이 바뀜 [RMP][BaseLib].
   봇은 바닐라 클라이언트가 보내는 메시지만 써야 함
2. **직렬화 포맷을 바꾸지 않는다.** (RMP는 slotId 2→4비트, 로비 리스트 3→5비트로 바꿔서 전원 설치가 필요한 모드가 됨.)
   즉 봇은 기본 정원(4명) 안의 빈자리만 채운다
3. **ModelDb(카드/유물 등 모델 목록)를 건드리지 않는다.** BaseLib은 `affects_gameplay: false`인데도
   ModelDb 해시가 바뀌어 멀티 검증에 실패했다는 보고가 있음 (BaseLib-StS2 issue #172, BaseLib v3.0.6 / 게임 v0.103.2 기준.
   최신 버전에서 해결됐는지는 미확인)
4. `mod_manifest.json`의 `affects_gameplay`를 `false`로 둔다. `true`면 게임플레이 모드 목록
   (`ModManager.GetGameplayRelevantModNameList()`, `id-version`)이 달라 입장이 막힘 [MM]
   **[검증 필요: 입장 시 비교하는 항목 전체 (버전, 모드 목록, ModelDb 해시, 메시지 테이블 해시 등)]**

### BaseLib 사용에 대한 의견
BaseLib은 자체 `INetMessage`(`CustomMessageWrapper`)를 정의하고 ModelDb 관련 패치도 있어서, **호스트만 설치해도
다른 참가자에게 BaseLib이 요구될 수 있음** (위 3번 이슈). 봇 모드는 호스트 전용이 목표이므로 BaseLib/ModTemplate 대신
**이 저장소의 matchmaker처럼 순수 Harmony + `[ModInitializer]`로 가는 것을 권장**. 결정은 디컴파일로 입장 검증 항목을
확인한 뒤에 확정.

---

## 4. 브랜치 고정

- matchmaker는 정식/베타 양쪽을 Compat 헬퍼(`LobbyPlayerCompat` 등)로 지원 중. 봇 모드는 훨씬 많은 내부 타입
  (동기화기, 액션, 메시지)을 건드리므로 양쪽 지원 비용이 큼
- 호스트와 참가자는 어차피 같은 브랜치·버전이어야 함
- **권장: 정식(public) 브랜치에 고정**하고, 디컴파일 대상 sts2.dll의 게임 버전을 이 문서에 기록

---

## 5. 디컴파일 체크리스트 (sts2.dll 확보 후)

```
ilspycmd -p -o reference/decompiled <게임폴더>/data_sts2_windows_x86_64/sts2.dll
```

1. 전송 계층
   - [ ] `INetHostHandler` 전체 멤버 (수신 콜백, 끊김 콜백)
   - [ ] `NetHost` 추상 타입(또는 인터페이스)과 `SteamHost` / `ENetHost`의 송신·브로드캐스트·피어 목록
   - [ ] `SteamHost` 피어 ID가 SteamID인지, 피어 수 제한을 어디서 거는지
2. 서비스 계층
   - [ ] `NetHostGameService` 수신 처리: `ShouldBroadcast` 중계 로직, 발신자 검증 (보낸 사람 ID와 메시지 내용의 플레이어 ID 대조 여부)
   - [ ] `NetMessageBus` 직렬화 진입점 (봇이 받은 바이트를 메시지 객체로 풀 때 재사용)
   - [ ] `MessageTypes` / `ActionTypes` 생성 방식 (정렬 기준, 모드 타입 포함 방식)
3. 입장/검증
   - [ ] 접속 직후 핸드셰이크·버전 확인 (`PeerVersionInfo` 등), 모드 목록·ModelDb 해시 비교 위치
   - [ ] `StartRunLobby` 입장 요청/응답, 캐릭터 선택·레디 메시지, 런 시작 메시지
   - [ ] `LoadRunLobby` (세이브 재개) 입장 흐름
4. 런 진행 중 대기 지점
   - [ ] `ConnectedPlayerIds` 참조처 전부 (= 봇이 응답해야 하는 지점 목록)
   - [ ] 턴 종료 처리 (액션인지 메시지인지, 전원 종료 대기 위치)
   - [ ] 카드 사용·포션·타겟 지정 액션
   - [ ] 맵 투표, 보상, 이벤트, 휴식처, 상점, 보물방, 고대 선택
   - [ ] `ChecksumTracker`: 클라이언트가 체크섬을 보내는 메시지/시점
   - [ ] `CombatStateSynchronizer`: 클라이언트가 보내는 동기화 메시지
5. 끊긴 플레이어 처리
   - [ ] 런 도중 플레이어가 끊겼을 때 그 캐릭터를 게임이 어떻게 처리하는지 (자동 턴 종료 등 기존 로직이 있으면 1차 봇에 활용 가능)

---

## 6. 단계 3(첫 봇)에 대한 메모

"매 턴 턴 종료만 하는 봇"으로는 런이 끝까지 진행되지 않을 가능성이 높다. 맵 투표·보상·이벤트 등
**모든 "전원 대기" 지점에서 봇이 뭔가 응답해야** 게임이 멈추지 않음. 그래서 첫 버전 범위를
"턴 종료 + 모든 대기 지점에서 기본값 선택(스킵/첫 번째 선택지/호스트 투표 따라가기)"으로 잡는 것을 제안.
정확한 목록은 위 4번 체크리스트 결과로 확정.
