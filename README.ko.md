[English](README.md) | [한국어](README.ko.md)

# TOPPING Enhanced Mixer

TOPPING E2x2 OTG용 Windows 믹서입니다. 가상 채널을 재생 버스 4개에 나눠 보내거나 버스 하나를 DAW 전용으로 쓸 수 있습니다. 장치의 Mix A–D와 하드웨어 루프백도 같은 창에서 조절합니다.

![재생 버스 4개와 입출력 설정 탭](docs/screenshots/main-ko.png)

## 설치 전 확인

- Windows 10 또는 11 x64와 TOPPING E2x2 OTG USB 드라이버 5.74가 필요합니다. 앱은 설치된 TOPPING API DLL이 지원 대상인 5.74.0.0 빌드인지 확인합니다.
- [.NET 9 Desktop Runtime (x64)](https://dotnet.microsoft.com/en-us/download/dotnet/9.0)을 설치하세요. Microsoft의 .NET 9 지원은 종료됐으며, 이 빌드는 여전히 .NET 9로 실행됩니다.
- 처음 드라이버를 구성할 때는 WHQL 서명된 x64 `tusbaudiodsp_mixer.sys` 또는 해당 파일이 들어 있는 서명된 `.msi`를 직접 준비하세요. 믹서의 네 자리 파일 버전은 설치된 USB 드라이버와 같아야 합니다 (예: `5.74.0.0`). ZIP에는 업체 드라이버가 들어 있지 않습니다.

## 설치

1. E2x2 OTG를 평소 사용하는 USB 포트에 연결합니다.
2. [최신 릴리스](https://github.com/sekkamoyou/topping-enhanced/releases/latest)에서 `ToppingEnhanced-win-x64.zip`을 내려받아 전체 압축을 풉니다.
3. 압축을 푼 폴더에서 `setup.cmd`를 실행합니다. 처음 설치하는 경우 준비한 믹서 드라이버를 선택하고 관리자 권한 요청을 승인합니다. 이미 믹서가 설치돼 있으면 앱만 업데이트할 수 있습니다.
4. 다시 연결하라는 안내가 나오면 같은 USB 포트에 연결합니다. 시작 메뉴에서 **TOPPING Enhanced Mixer**를 실행합니다.

설치 상태만 확인하려면 `setup.cmd -CheckOnly`를 실행합니다. 설치 프로그램의 언어는 `-Lang ko` 또는 `-Lang en`으로 지정할 수 있습니다.

## 가상 채널

설치할 때 기본으로 스테레오 채널 12쌍을 구성하고, 앱에서는 처음 6쌍을 활성화합니다. **Multi-Bus**, 재생 버스 메뉴 또는 빈 버스 영역에서 **가상 채널 추가**를 선택합니다. 특정 채널을 기존 설정과 함께 되살리려면 버스나 빈 영역의 **가상 채널 복원**을 씁니다. 채널을 빼려면 카드에 마우스를 올려 **×**를 누르거나 우클릭 메뉴에서 **채널 제거**를 선택합니다.

기본 구성에서는 0~12쌍을 자유롭게 쓸 수 있습니다. 이미 구성된 채널을 추가하거나 제거할 때는 관리자 승인이나 장치 재시작이 필요 없습니다. 제거한 채널을 사용 중인 오디오는 끊길 수 있습니다. 이전 설치에서 채널이 모자라면 **Multi-Bus → 드라이버 풀 12쌍으로 확장…**을 한 번 실행하세요. 이때는 관리자 승인이 필요하고 오디오가 잠시 끊깁니다.

활성 채널의 `Virt Out`은 Windows 소리 설정에서 사용할 수 있습니다. 가상채널 루프백은 기본으로 꺼져 있고 레벨은 0 dB입니다. 루프백을 켜면 해당 `Virt In`이 활성화됩니다. 채널을 제거하면 두 장치가 모두 사용 안 함으로 바뀝니다. Windows가 장치 상태 변경을 거부해도 믹서 화면에는 추가·제거가 반영됩니다.

가상 채널 한쪽의 이름을 바꾸면 짝이 되는 Windows 재생·녹음 장치에도 같은 이름을 적용합니다. 이름을 지우면 각 장치의 기본 번호 이름으로 돌아갑니다. Windows 이름을 바꿀 때는 관리자 승인이 필요할 수 있습니다. 재연결 후 이름이 돌아갔다면 **설정 → Windows 이름 복원**을 사용하세요.

## 하드웨어 설정과 프리셋

하드웨어 설정은 잠긴 상태로 시작합니다. 편집하려면 자물쇠를 풀고, 48V를 켜거나 끌 때는 매번 확인하세요. 아날로그 LINK를 켜면 게인, 음소거, SOLO, MON, 위상 반전이 두 입력에 함께 적용됩니다. INST와 48V는 입력마다 따로 설정합니다.

하드웨어 편집값은 `%APPDATA%\topping-enhanced\hardware-state.json`에 저장합니다. 앱을 다시 열면 화면에 저장값을 불러오며 장치 설정은 건드리지 않습니다. 앱은 Control Center의 `.TPwork`를 읽기만 합니다. Control Center에서 작업공간을 저장하면 바뀐 항목만 가져오고 나머지 앱 설정은 유지합니다. Control Center에서 저장하지 않은 페이더 변경은 HID로 들어오지 않습니다.

**설정**에서 라우팅, 레벨, 가상채널 루프백, 장치 이름을 JSON 프리셋으로 내보내거나 가져올 수 있습니다. 가져온 이름을 Windows에도 적용할지는 따로 묻습니다. 트레이 동작, 자동 실행, 언어도 이 메뉴에서 바꿉니다. **Windows 설정 따름**은 표시 언어가 한국어일 때 한국어를 쓰고, 그 외에는 영어를 씁니다.

[하드웨어 믹서 화면](docs/screenshots/hardware-mixer-en.png)

## 제거 및 드라이버 복원

**설정 → 종료** 또는 트레이 메뉴에서 앱을 종료한 뒤 `uninstall.cmd`를 실행합니다. 드라이버 설정도 되돌리려면 복원을 선택하세요. 복원을 건너뛰면 앱만 제거합니다. 바로 복원을 요청하려면 `uninstall.cmd -Rollback`을 실행합니다.

드라이버를 복원할 때는 설치 당시의 USB 포트에 장치를 연결하고 관리자 권한 요청을 승인합니다. 레지스트리 백업은 `%LOCALAPPDATA%\ToppingEnhanced\backups`에 있습니다. 복원 전에 `uninstall.cmd -CheckOnly`로 백업을 확인할 수 있습니다.

## 빌드와 테스트

Windows x64에 [.NET 9 SDK](https://dotnet.microsoft.com/en-us/download/dotnet/9.0)를 설치하세요. 레지스트리 구성 테스트에는 Node.js도 필요합니다.

```powershell
$env:TOPPING_LIVE_SMOKE = '0'
dotnet build app/ToppingEnhanced.sln -c Release
dotnet test app/ToppingEnhanced.sln -c Release --filter 'FullyQualifiedName!~LiveSmokeTests'
node --test
.\launch-mixer.cmd --mock --read-only
.\scripts\package-release.ps1
```

실제 장치에 연결하려면 옵션 없이 `launch-mixer.cmd`를 실행합니다. 패키징은 오프라인 미리보기를 실행한 뒤 `dist/ToppingEnhanced-win-x64.zip`을 만듭니다. 신호 경로와 설정 파일은 [아키텍처 문서](docs/ARCHITECTURE.md)에 정리했습니다.

## 라이선스

앱, 스크립트, 문서에는 [GNU GPL 버전 3](LICENSE)이 적용됩니다. TOPPING, Thesycon과 관련 없는 독립 프로젝트입니다. 업체 소프트웨어는 해당 배포 조건에 따라 직접 준비해 사용하세요. 각 배포판의 소스는 GitHub Releases의 같은 태그에서 받을 수 있습니다.
