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
4. Open TOPPING Enhanced Mixer from Start. Setup provisions 12 stereo
   pairs by default and the app starts with six active. Add or remove
   pairs in the app without UAC or a restart. Virtual Loopback starts off.
   Turn it on for a pair to enable Virt In.
   Removing a pair can stop streams using it.
5. Hardware starts locked. A 48V change always asks for confirmation.
   Hardware edits are saved locally. The app only reads Control Center's
   .TPwork files and picks up changes when Control Center saves them.
6. Quit from Settings or the tray, then run uninstall.cmd. Choose stock
   restoration to roll back the driver, or run uninstall.cmd -Rollback.
   Use the original USB port for rollback. Backups are kept under
   %LOCALAPPDATA%\ToppingEnhanced\backups.

한국어

1. TOPPING USB 드라이버 5.74를 설치하고 E2x2 OTG를 연결합니다.
2. .NET 9 Desktop Runtime (x64)을 설치합니다. Microsoft의 .NET 9 지원은
   종료됐으며, 이 빌드는 여전히 .NET 9가 필요합니다.
   https://dotnet.microsoft.com/en-us/download/dotnet/9.0
3. ZIP 전체를 압축 해제하고 setup.cmd를 실행합니다. 처음 설치하는 경우
   WHQL 서명된 x64 tusbaudiodsp_mixer.sys 또는 해당 파일이 들어 있는
   서명된 MSI를 직접 준비합니다. 네 자리 파일 버전은 USB 드라이버와
   같아야 합니다 (예: 5.74.0.0). 이미 구성했다면 앱만 업데이트할 수 있습니다.
4. 시작 메뉴에서 TOPPING Enhanced Mixer를 실행합니다. 기본 구성은
   스테레오 채널 12쌍이며, 앱에서 처음 6쌍을 활성화합니다. 채널은 앱에서
   관리자 승인이나 장치 재시작 없이 추가하거나 제거할 수 있습니다.
   가상채널 루프백은 기본으로 꺼져 있고, 켜면 해당 Virt In이 활성화됩니다.
   제거한 채널을 사용 중인 오디오는 끊길 수 있습니다.
5. 하드웨어는 잠긴 상태로 시작합니다. 48V 변경에는 매번 확인이 필요합니다.
   하드웨어 편집값은 앱에 저장됩니다. Control Center에서 저장한 .TPwork는
   읽기만 하며 앱에서 수정하지 않습니다.
6. 설정이나 트레이에서 앱을 종료한 뒤 uninstall.cmd를 실행합니다.
   기본 드라이버로 돌아가려면 복원을 선택하거나 uninstall.cmd -Rollback을
   실행합니다. 설치 당시의 USB 포트를 사용합니다. 백업 위치는
   %LOCALAPPDATA%\ToppingEnhanced\backups입니다.

setup.cmd -CheckOnly -Lang en
uninstall.cmd -CheckOnly -Lang ko

-CheckOnly reports status. -Lang selects the interface language.
-CheckOnly는 상태만 확인합니다. -Lang으로 표시 언어를 지정합니다.

GNU GPL version 3 (see LICENSE). Matching source is in the GitHub release tag.
GNU GPL 버전 3 (LICENSE 참고). 대응하는 소스는 GitHub 릴리스 태그에 있습니다.
