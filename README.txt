TOPPING Enhanced Mixer for Windows x64
Unofficial project / 비공식 프로젝트

English

1. Connect the E2x2 OTG with the TOPPING USB driver 5.74 installed.
2. Install the .NET 9 Desktop Runtime (x64). Microsoft no longer supports
   .NET 9. This build still requires it.
   https://dotnet.microsoft.com/en-us/download/dotnet/9.0
3. Extract the whole ZIP and run setup.cmd. For a new mixer installation,
   supply your own WHQL-signed x64 tusbaudiodsp_mixer.sys or a signed MSI
   containing it. Match the four-part version of the USB driver, for example
   5.74.0.0. If the driver is already set up, choose the app-only update.
4. Open TOPPING Enhanced Mixer from Start. Full setup adds 12 ordinary
   stereo playback pairs, 12 matching recording pairs, and one dedicated
   Stream Mix recording pair. The app starts with six ordinary pairs
   active. Add or remove pairs within the installed pool without UAC or
   a device restart. Virtual Loopback starts off. Enable it per pair to
   expose Virt In. Removing a pair can stop streams using it.
5. Hardware starts locked. A 48V change always asks for confirmation.
   Hardware edits are saved locally. The app only reads Control Center's
   .TPwork files and picks up changes when Control Center saves them.
6. Quit from Settings or the tray, then run uninstall.cmd. Choose stock
   restoration to roll back the driver, or run uninstall.cmd -Rollback.
   Use the original USB port for rollback. Backups are kept under
   %LOCALAPPDATA%\ToppingEnhanced\backups.

Individual OBS loopbacks

Keep your separate Audio Input Capture sources. In Settings, open
Hardware loopback diagnostics and choose Start diagnostics. Use Mark an
audio issue to timestamp a report, then Stop and save and Open log folder.
The session logs packet statistics without saving audio and stops on
quit or after four hours. Stream Mix can stay off.

Stream Mix for OBS

For a combined source, turn on Settings → Stream Mix. New sends start muted. Unmute
the channels you want to send, add an Audio Input Capture source in OBS,
and choose Stream Mix. On older pools, approve the one-time expansion to
use Stream Mix. Existing channels and loopback settings are preserved.
Stream Mix toggles on an active pool need no device restart.

If Windows blocks an expansion restart, close audio apps using the
device. Choose Retry Stream Mix driver restart in Settings and confirm.
Reconnect to the original USB port only if software retry fails.

To restore a pre-expansion pool, quit the app and open an administrator
terminal in this folder. Run setup.cmd -RestoreLegacyPool and confirm.
Use the original USB port. A matching backup from an earlier expansion
is required.

Stream Deck

Use Stream Deck 7.6 or later. Open the separate
com.sekkamoyou.topping-enhanced.streamDeckPlugin file from this release.
The plugin has its own version number.
Run both apps as the same Windows user with normal privileges and turn on
Settings → Stream Deck Integration in the mixer. It is off by default.

On Neo, add four Select Target keys across the top. Give each a fixed
target, with an optional icon and short label. Across the bottom, add
Volume (Decrease volume), Mute (Toggle mute), Volume (Increase volume),
and Mixer Window (Show mixer or Hide mixer). Set both Volume keys and
Mute to Selected target on this Stream Deck. Drag Mixer Infobar onto
the display below the keys and leave its target on the same shared option,
or choose a fixed target. The display-only action shows status and L/R
signal levels when both are available. The selected key's display label
leaves the mixer channel name intact.

Auto uses compact keys when Mixer Infobar is active on Neo and detailed
keys elsewhere. Choose Compact or Detail to set the key layout manually.
On other models you can also bind a key directly to a fixed target.
On Stream Deck +, add Volume to a dial for 1 dB per tick, 5 dB per
pressed tick, press-to-mute, and a touch reset (0 dB by default).

Unlock the hardware deck to adjust a hardware target. For optical output,
choose the available SPDIF OUT target. Use Stream Mix master or sends to
adjust the OBS feed. Set device options and routing in the mixer.

한국어

1. TOPPING USB 드라이버 5.74를 설치하고 E2x2 OTG를 연결합니다.
2. .NET 9 Desktop Runtime (x64)을 설치합니다. Microsoft의 .NET 9 지원은
   종료됐으며, 이 빌드는 여전히 .NET 9가 필요합니다.
   https://dotnet.microsoft.com/en-us/download/dotnet/9.0
3. ZIP 전체를 압축 해제하고 setup.cmd를 실행합니다. 처음 설치하는 경우
   WHQL 서명된 x64 tusbaudiodsp_mixer.sys 또는 해당 파일이 들어 있는
   서명된 MSI를 직접 준비합니다. 네 자리 파일 버전은 USB 드라이버와
   같아야 합니다 (예: 5.74.0.0). 이미 구성했다면 앱만 업데이트할 수 있습니다.
4. 시작 메뉴에서 TOPPING Enhanced Mixer를 실행합니다. 전체 설치에서는
   일반 스테레오 재생 12쌍, 그에 대응하는 녹음 12쌍, 스트림 믹스 전용 녹음
   1쌍을 구성합니다. 앱을 처음 실행하면 일반 채널 6쌍이 활성화됩니다.
   설치된 풀 안에서 채널을 추가하거나 제거할 때는 관리자 승인이나 장치
   재시작이 필요 없습니다. 가상채널 루프백은 기본으로 꺼져 있습니다.
   채널별로 켜면 해당 Virt In이 활성화됩니다. 제거한 채널을 사용 중인
   오디오는 끊길 수 있습니다.
5. 하드웨어는 잠긴 상태로 시작합니다. 48V 변경에는 매번 확인이 필요합니다.
   하드웨어 편집값은 앱에 저장됩니다. Control Center에서 저장한 .TPwork는
   읽기만 하며 앱에서 수정하지 않습니다.
6. 설정이나 트레이에서 앱을 종료한 뒤 uninstall.cmd를 실행합니다.
   기본 드라이버로 돌아가려면 복원을 선택하거나 uninstall.cmd -Rollback을
   실행합니다. 설치 당시의 USB 포트를 사용합니다. 백업 위치는
   %LOCALAPPDATA%\ToppingEnhanced\backups입니다.

OBS 개별 루프백 진단

OBS의 오디오 입력 캡처 소스를 각각 유지한 채 설정 → 하드웨어 루프백 진단에서
진단 시작을 선택합니다. 잡음 시각 표시로 제보 시각을 남기고 종료 및 저장 후
로그 폴더 열기로 확인합니다. 음성은 저장하지 않으며 앱 종료 시 또는 4시간 후
자동으로 끝납니다. 스트림 믹스를 켤 필요가 없습니다.

OBS용 스트림 믹스

소스를 합치려면 설정 → 스트림 믹스를 켭니다. 새 전송은 기본으로 음소거됩니다.
방송에 넣을 채널만 음소거를 풀고 OBS에서 오디오 입력 캡처 소스를 추가해
Stream Mix를 선택하세요. 기존 풀에서 스트림 믹스를 쓰려면 한 번만 확장을
승인하세요. 기존 채널과 루프백 설정은 유지됩니다. 활성 풀에서 스트림 믹스를
켜거나 끌 때는 장치를 다시 시작할 필요가 없습니다.

확장 중 Windows가 장치 재시작을 막으면 장치를 사용 중인 오디오 앱을 닫고
설정에서 스트림 믹스 드라이버 다시 시작 재시도…를 선택해 확인합니다.
소프트웨어 재시도도 실패할 때만 원래 USB 포트에 다시 연결하세요.

확장 전 풀로 돌아가려면 앱을 종료하고 압축을 푼 폴더에서 관리자 터미널을
열어 setup.cmd -RestoreLegacyPool을 실행하고 확인합니다. 원래 USB 포트에
연결하고, 이전 확장 과정에서 생성된 백업을 사용하세요.

Stream Deck

Stream Deck 7.6 이상이 필요합니다. 같은 릴리스의 별도 파일인
com.sekkamoyou.topping-enhanced.streamDeckPlugin을 열어 설치합니다.
플러그인은 믹서와 버전을 따로 관리합니다.
두 앱을 같은 Windows 사용자 계정에서 일반 권한으로 실행하고 믹서의
설정 → Stream Deck 연동을 켭니다. 이 연결은 기본으로 꺼져 있습니다.

Neo의 위쪽 키 네 개에 대상 선택을 배치하고 각 키에 고정 대상을 지정합니다.
아이콘과 짧은 표시 이름도 지정할 수 있습니다. 아래쪽에는 왼쪽부터
볼륨 낮추기, 음소거 전환, 볼륨 높이기, 믹서 표시 또는 믹서 숨기기를
배치합니다. 두 볼륨 키와 음소거 키에는 이 Stream Deck에서 선택한 대상을
지정합니다. 키 아래 화면에 믹서 인포바를 배치하고 같은 공용 대상 옵션을
선택하거나 고정 대상을 지정합니다. 표시용 인포바에는 상태와 수신 가능한 L/R
신호 레벨이 표시됩니다. 선택 키의 표시 이름을 바꿔도 믹서의 채널 이름은
그대로입니다.

키 레이아웃의 자동은 Neo에서 믹서 인포바가 표시될 때 간결한 방식을,
그 외에는 자세한 방식을 사용합니다. 간결하게나 자세히를 직접 고를 수도 있습니다.
다른 모델에서도 키에 고정 대상을 바로 지정할 수 있습니다. Stream Deck +의
다이얼에 볼륨을 배치하면 한 칸당 1 dB, 누른 채 돌릴 때는 5 dB씩 조절하며,
누르면 음소거를 전환하고 터치하면 설정값으로 복원합니다 (기본값 0 dB).

하드웨어를 조절할 때만 잠금을 해제하세요.
광 출력은 사용할 수 있는 SPDIF OUT 대상을, OBS 피드는 스트림 믹스
마스터나 전송을 고릅니다. 장치 설정과 라우팅은 믹서에서 조작합니다.

setup.cmd -CheckOnly -Lang en
uninstall.cmd -CheckOnly -Lang ko

-CheckOnly reports status. -Lang selects the interface language.
-CheckOnly는 상태만 확인합니다. -Lang으로 표시 언어를 지정합니다.

GNU GPL version 3 (see LICENSE). Matching source is in the GitHub release tag.
GNU GPL 버전 3 (LICENSE 참고). 대응하는 소스는 GitHub 릴리스 태그에 있습니다.

The official TOPPING wordmark is a TOPPING trademark, excluded from the
project’s GPL license.
공식 TOPPING 워드마크는 TOPPING의 상표이며 이 프로젝트의 GPL 적용 대상에서
제외됩니다.
https://www.toppingaudio.com/images/logo@2x.png
