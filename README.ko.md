[English](README.md) | [한국어](README.ko.md)

# TOPPING Enhanced Mixer

> **TOPPING Enhanced Mixer는 TOPPING의 공식 제품이 아닙니다.** 독립적으로 개발한 오픈 소스 프로젝트입니다.

TOPPING E2x2 OTG용 Windows 믹서입니다. 가상 채널을 재생 버스 4개에 나눠 보내거나 버스 하나를 DAW 전용으로 쓸 수 있습니다. 장치의 Mix A–D와 하드웨어 루프백도 같은 창에서 조절합니다.

![재생 버스 4개와 하드웨어 덱](docs/screenshots/main-ko.png)

## 설치 전 확인

- Windows 10 또는 11 x64와 TOPPING E2x2 OTG USB 드라이버 5.74가 필요합니다. 앱은 설치된 TOPPING API DLL이 지원 대상인 5.74.0.0 빌드인지 확인합니다.
- [.NET 9 Desktop Runtime (x64)](https://dotnet.microsoft.com/en-us/download/dotnet/9.0)을 설치하세요. Microsoft의 .NET 9 지원은 종료됐으며, 이 빌드는 여전히 .NET 9로 실행됩니다.
- 처음 드라이버를 구성할 때는 WHQL 서명된 x64 `tusbaudiodsp_mixer.sys` 또는 해당 파일이 들어 있는 서명된 `.msi`를 직접 준비하세요. 믹서의 네 자리 파일 버전은 설치된 USB 드라이버와 같아야 합니다 (예: `5.74.0.0`). ZIP에는 업체 드라이버가 들어 있지 않습니다.

## 설치

1. E2x2 OTG를 평소 사용하는 USB 포트에 연결합니다.
2. [최신 릴리스](https://github.com/sekkamoyou/topping-enhanced/releases/latest)에서 `ToppingEnhanced-win-x64.zip`을 내려받아 전체 압축을 풉니다.
3. 압축을 푼 폴더에서 `setup.cmd`를 실행합니다. 처음 설치하는 경우 준비한 믹서 드라이버를 선택하고 관리자 권한 요청을 승인합니다. 이미 믹서가 설치돼 있으면 앱만 업데이트할 수 있습니다.
4. Windows가 처음 장치를 다시 시작할 때 실패하면 장치를 사용 중인 오디오 앱을 닫고 재시도하세요. 소프트웨어 재시도도 실패하면 같은 USB 포트에 다시 연결합니다. 시작 메뉴에서 **TOPPING Enhanced Mixer**를 실행합니다.

설치 상태만 확인하려면 `setup.cmd -CheckOnly`를 실행합니다. 설치 프로그램의 언어는 `-Lang ko` 또는 `-Lang en`으로 지정할 수 있습니다.

## 가상 채널

전체 설치에서는 스테레오 재생 `Virt Out` 12쌍, 그에 대응하는 녹음 `Virt In` 12쌍, 스트림 믹스 전용 녹음 1쌍을 구성합니다. 앱을 처음 실행하면 일반 채널 6쌍이 활성화됩니다.

**Multi-Bus**, 재생 버스 메뉴 또는 빈 버스 영역에서 **가상 채널 추가**를 선택합니다. 기존 설정과 함께 되살리려면 버스나 빈 영역의 **가상 채널 복원**을 사용합니다. 채널을 빼려면 카드에 마우스를 올려 **×**를 누르거나 우클릭 메뉴에서 **채널 제거**를 선택합니다.

설치된 풀 안에서 채널을 추가하거나 제거할 때는 관리자 승인이나 장치 재시작이 필요 없습니다. 제거한 채널을 사용 중인 오디오는 끊길 수 있습니다. 활성 채널의 `Virt Out`은 Windows 소리 설정에서 사용할 수 있습니다. **가상채널 루프백**은 기본으로 꺼져 있고 레벨은 0 dB입니다. 채널별 루프백을 켜면 해당 `Virt In`이 활성화됩니다. 채널을 제거하면 두 장치가 모두 비활성화됩니다. Windows가 장치 상태 변경을 거부해도 믹서에는 추가·제거가 반영됩니다.

한쪽 이름을 바꾸면 짝이 되는 Windows 재생·녹음 장치에도 같은 이름을 적용합니다. 이름을 지우면 장치별 기본 번호 이름으로 돌아갑니다. Windows 이름을 변경할 때 관리자 승인이 필요할 수 있습니다. 재연결 후 저장한 이름을 다시 적용하려면 **설정 → Windows 이름 복원**을 사용하세요.

## OBS용 스트림 믹스

**설정 → 스트림 믹스**를 켜면 다섯 번째 레인이 나타납니다. 스트림 믹스의 마스터와 채널별 스테레오 전송은 재생 버스 4개, DAW 모드, 개별 루프백과 독립적입니다. **새 전송은 기본으로 음소거됩니다.** 방송에 넣을 채널만 음소거를 풀고, OBS에서 **오디오 입력 캡처** 소스를 추가해 **Stream Mix**를 선택하세요. 앱은 Windows에서 녹음 장치를 사용할 수 있을 때까지 전송을 기다립니다.

![독립 스트림 믹스와 채널별 스테레오 전송](docs/screenshots/stream-mix-ko.png)

스트림 믹스는 기본으로 꺼져 있습니다. 마스터와 전송 레벨, 음소거 상태는 앱 설정과 JSON 프리셋에 저장됩니다. 스트림 믹스를 끄거나 일반 채널을 제거해도 저장한 전송 설정은 유지됩니다.

기존 풀에서도 일반 채널과 루프백은 그대로 쓸 수 있습니다. 재생·녹음이 각각 12쌍 이하인 기존 구성에서 스트림 믹스를 쓰려면 **스트림 믹스**를 선택하고 한 번만 확장을 승인하세요. 기존 채널과 설정은 유지됩니다. 관리자 승인이 필요하며 오디오가 잠시 끊길 수 있습니다. 재생 12쌍·녹음 13쌍 구성이 감지되면 **설정**에서 스트림 믹스를 켜세요. 일반 설정 변경, 활성 풀에서 스트림 믹스 켜기·끄기, 앱만 업데이트하는 경우에는 장치 재시작이 필요 없습니다.

Windows가 장치 재시작을 막으면 장치를 사용 중인 오디오 앱을 종료하세요. Windows가 어떤 앱인지 알려 주면 화면에 이름이 표시됩니다. **설정 → 스트림 믹스 드라이버 다시 시작 재시도…**를 선택하고 확인하세요. 소프트웨어 재시도도 실패할 때만 원래 USB 포트에 다시 연결하세요. Windows에서 녹음 장치를 찾는 중이면 앱이 자동으로 다시 확인합니다.

확장 구성이 드라이버에서 작동하지 않으면 앱을 종료하고 압축을 푼 폴더에서 관리자 터미널을 열어 `setup.cmd -RestoreLegacyPool`을 실행합니다. 확장 전에 기록한 풀을 복원하며, 같은 장치와 USB 포트에 해당하는 확장 백업이 있어야 합니다. 처음부터 전체 설치를 한 경우에는 복원할 이전 풀이 없습니다.

## 하드웨어 설정과 프리셋

하드웨어 설정은 잠긴 상태로 시작합니다. 편집하려면 자물쇠를 풀고, 48V를 켜거나 끌 때는 매번 확인하세요. 샘플레이트와 ASIO 버퍼는 공통 하드웨어 덱 헤더에 있습니다.

| 탭 | 조작 항목 |
| --- | --- |
| **하드웨어 입력** | Analog IN 1/2와 Mobile IN의 레벨 및 입력 설정. 아날로그 LINK를 켜면 게인, 음소거, SOLO, MON, 위상 반전을 두 입력에 함께 적용합니다. INST와 48V는 입력마다 따로 설정합니다. |
| **하드웨어 출력** | 메인, Mobile(OTG), 광 S/PDIF 출력과 Monitor Mix, 헤드폰 게인. |
| **하드웨어 믹서** | Mix A–D의 입력 및 재생 레벨. |
| **하드웨어 루프백** | 하드웨어 루프백 소스 및 레벨. |
| **가상채널 루프백** | 개별 `Virt In` 녹음 경로. |

출력 스트립마다 소스 선택, 스테레오 미터, 음소거, L/R 페이더가 있습니다. 페이더 범위는 꺼짐부터 0 dB까지이며, L/R을 따로 조절할 수 있습니다. LINK를 켜면 낮은 쪽 레벨로 맞추고 한쪽이라도 음소거 상태면 양쪽을 음소거합니다. 메인 스트립에는 헤드폰, TRS, AUX 스위치도 있습니다. 스트립 이름은 Control Center 작업공간에서 가져옵니다. 사용자 지정 이름에 마우스를 올리면 물리 출력 이름을 볼 수 있습니다. 광 출력을 조절하려면 작업공간에 해당 출력 설정이 있어야 합니다.

![메인, Mobile, 광 출력 조절 화면](docs/screenshots/hardware-outputs-ko.png)

![Mix A–D를 조절하는 하드웨어 믹서](docs/screenshots/hardware-mixer-ko.png)

하드웨어 편집값은 `%APPDATA%\topping-enhanced\hardware-state.json`에 저장합니다. 앱을 다시 열면 화면에 저장값을 불러옵니다. 이때 장치 설정을 바꾸지는 않습니다. 앱은 Control Center의 `.TPwork`를 읽기만 합니다. Control Center에서 작업공간을 저장하면 바뀐 항목만 가져오고 나머지 앱 설정은 유지합니다. Control Center에서 저장하지 않은 페이더 변경은 HID로 들어오지 않습니다.

**설정**에서 라우팅, 레벨, 루프백, 스트림 믹스, 장치 이름을 JSON 프리셋으로 내보내거나 가져올 수 있습니다. 가져온 이름을 Windows에도 적용할지는 따로 묻습니다. 트레이 동작, 자동 실행, 언어도 이 메뉴에서 바꿉니다. **Windows 설정 따름**은 표시 언어가 한국어일 때 한국어를 쓰고, 그 외에는 영어를 씁니다.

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

프로젝트의 코드, 스크립트, 문서에는 [GNU GPL 버전 3](LICENSE)이 적용됩니다. 공식 TOPPING 워드마크는 TOPPING의 상표이며 이 프로젝트의 GPL 적용 대상에서 제외됩니다. TOPPING이나 Thesycon과 제휴 관계가 없습니다. 업체 소프트웨어는 해당 배포 조건에 따라 직접 준비해 사용하세요. 각 배포판의 소스는 GitHub 릴리스의 해당 태그에서 받을 수 있습니다. [TOPPING 워드마크 출처](https://www.toppingaudio.com/images/logo@2x.png)
