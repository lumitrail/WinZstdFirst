# ZSTD 좋아요 써보세요
- ZSTD는 zip, 7z, rar처럼 압축 방식입니다.
	- z standard라고 합니다.
- ZSTD는 빠릅니다!
	- 샘플 폴더 하나(381MB, 파일 3,703개)를 압축하고 풀어 봄
		- 압축: zip 3.3초 → zst 0.8초 (약 4배 빠름)
		- 해제: zip 4.4초 → zst 2.8초 (약 1.6배 빠름)
		- 결과 크기: zip 150MB → zst 130MB (원본의 39% → 34%)
	- 같은 내용을 큰 파일 하나(384MB)로 만들어서 해 봄
		- 압축: zip 20.9초 → zst 0.7초 (약 30배 빠름)
		- 해제: zip 1.6초 → zst 0.8초 (약 2배 빠름)
		- 결과 크기: zip 140MB → zst 130MB
	- 실험 조건:
		- zip은 7-Zip 26.06의 "보통"(`-mx5`)
		- zst는 기본값(레벨 3)
		- Ryzen 5 7500F(6코어 12스레드), NVMe SSD, 3번 잰 중앙값. 데이터는 .NET SDK 폴더(실행 파일 위주)
## 하지만 사용이 불편
- 여러 파일 압축을 지원 안 해서 .tar로 묶고 나서 .zst로 압축해야 함
- 리눅스에서는 일상이지만, windows에서는 낯선 사용법임
- 현재 windows에서는 zst 사용을 편리하게 만든 앱이 잘 없음(못 찾음)
## 그래서 만들었음!
# WinZstdFirst
Windows에서 `.tar.zst`를 만들고 푸는 프로그램.
64비트의 Windows 10 또는 Windows 11에서 사용 가능!

라이선스: MIT (대충 자유롭게 사용하시라는 뜻)

임시 파일을 만들지 않고 스트림으로만 처리하며, (대충 효율적이라는 뜻)
탐색기 우클릭 메뉴에서 바로 쓸 수 있습니다. (대충 편리하다는 뜻)
# 무설치

설치 프로그램은 없습니다.
`WinZstdFirst.exe` 하나만 있으면 되는데, 이리저리 옮기지만 마세요.

근데, 탐색기 우클릭 메뉴 사용하려면 등록은 해야 함.

1. `WinZstdFirst.exe`를 원하는 폴더에 둡니다.
2. 실행한 뒤 메인 창의 `등록` 버튼을 누르면 탐색기 우클릭 메뉴가 생깁니다.
	1. 관리자 권한 불필요! (현재 사용자에게만 등록됨)
3. exe를 다른 폴더로 옮겼다면 메인 창의 `다시 등록`을 누릅니다.

우클릭 메뉴를 없애려면 메인 창의 `해제`를 누른 후 exe를 삭제하면 별다른 흔적 없이 지워짐.

> Windows 11에서는 우클릭 → "더 많은 옵션 표시"(또는 Shift+F10) 안에 메뉴가 있습니다.
# 기능
zst만 다룹니다!
다른 압축 형식들은 이미 훌륭한 프로그램들이 많음!
암호화, 분할압축은 지원 안 해요!

- **압축**: 파일과 폴더를 `.tar.zst`로 묶습니다.
	- 압축 레벨과 멀티스레드 사용 여부를 고를 수 있습니다
	- 기본값도 충분히 좋음!
		- 압축 레벨 3, 논리 코어 수만큼 스레드
- **해제**: `.tar.zst`, `.tzst`, `.zst`를 풉니다.
	- 내용을 보고 자동으로 구분합니다.
- **내용 보기**: 디스크에 풀지 않고 압축 파일 안의 목록을 봅니다.
	- 압축된 파일이 크면 느릴 수도 있습니다.
		- 컴퓨터 사양에 따라 10GB면 6초 쯤?
- **탐색기 우클릭 메뉴**: 압축, 바로 압축, 여기에 풀기, 내용 보기.
	- 우클릭으로  끌어다 놓아서 압축하기 및 풀기도 있음
- **Windows 알림**: 작업이 끝나면 진행 창이 닫히고 알림으로 결과를 알려줍니다.
	- 알림을 누르면 결과 폴더가 열립니다.
- **다른 작업을 방해하지 않음**: 작업은 낮은 우선순위로 시작합니다.
	- 진행 창에서 "작업 우선 순위 높게"를 켜면 보통 우선순위로 바뀝니다.
- **한국어 / 영어**: Windows 표시 언어가 한국어면 한국어, 그 외에는 영어로 나옵니다.

# 알아둘 점

- **이름 규칙**: 파일 하나를 바로 압축하면 확장자를 뺀 이름이 됩니다(`report.docx` → `report.tar.zst`). 같은 이름이 이미 있으면 새 이름(`이름 (2)`)으로 저장할지, 덮어쓸지 묻습니다.
- **파일 속성**: 수정 시각만 보존합니다. 읽기 전용·숨김 같은 Windows 속성과 권한(ACL)은 보존하지 않습니다.
- **링크**: 심볼릭 링크와 정션은 압축할 때도, 풀 때도 건너뜁니다.
- **안전하지 않은 항목**: `..`으로 대상 폴더를 벗어나는 항목은 풀지 않습니다. Windows에서 쓸 수 없는 이름은 바꿔서 풀고 경고로 알려줍니다.
- **긴 경로**: 260자가 넘는 경로도 처리합니다.
- **내용 보기 속도**: tar에는 목차가 없어서 압축 파일을 끝까지 읽어야 목록이 다 나옵니다. 고른 항목만 풀 때도 전체를 다시 읽습니다.
- **처음 실행**: 단일 exe 안의 그래픽 라이브러리가 `%TEMP%\.net\WinZstdFirst\`에 한 번 풀립니다.
- **임시 파일**: 압축·해제하는 데이터는 임시 파일로 쓰지 않습니다.

# 기타
## 명령줄

```powershell
WinZstdFirst.exe compress "C:\경로\폴더"            # 압축 창 열기
WinZstdFirst.exe compress-quick "C:\경로\폴더"      # 바로 압축
WinZstdFirst.exe extract "C:\경로\파일.tar.zst"     # 압축 풀기 창 열기
WinZstdFirst.exe extract-quick "C:\경로\파일.tar.zst"   # 여기에 풀기
WinZstdFirst.exe open "C:\경로\파일.tar.zst"        # 내용 보기
WinZstdFirst.exe register                          # 우클릭 메뉴 등록
WinZstdFirst.exe unregister                        # 우클릭 메뉴 해제
```

명령 없이 경로만 주면 압축 파일 1개는 내용 보기로, 그 외는 압축 창으로 엽니다.

## 빌드

필요한 것: .NET SDK 10.0(`global.json`으로 고정). 단일 exe를 게시하려면 Visual Studio(2022 또는 2026)의 "C++를 사용한 데스크톱 개발" 워크로드와 PowerShell 7(`pwsh`)도 필요합니다.

```powershell
dotnet build WinZstdFirst.sln
```

```powershell
dotnet test tests\WinZstdFirst.Core.Tests
```

```powershell
dotnet run --project src\WinZstdFirst.App
```

```powershell
dotnet publish src\WinZstdFirst.App -p:PublishProfile=SingleExe
```

게시 결과는 `publish\WinZstdFirst.exe`입니다(약 187MB, .NET 런타임 포함). 게시할 때 셸 확장 DLL(C++)을 먼저 빌드해 exe 안에 넣습니다. `dotnet build`로 만든 exe에는 이 DLL이 없을 수 있고, 그때는 우클릭 메뉴가 레지스트리 verb 방식으로 등록되며 끌어다 놓기 메뉴는 빠집니다.

## 구조

| 폴더 | 내용 |
|------|------|
| `src/WinZstdFirst.Core` | UI 없는 라이브러리. `TarZstArchive`가 압축·해제·목록의 진입점입니다 |
| `src/WinZstdFirst.App` | Avalonia UI(`WinZstdFirst.exe`) |
| `src/WinZstdFirst.Shell` | 탐색기 셸 확장 DLL(C++) |
| `tests/WinZstdFirst.Core.Tests` | xUnit 테스트 |
| `docs` | 결정 사항([DECISIONS.md](docs/DECISIONS.md)), 셸 확장 설계([SHELL-EXTENSION-DESIGN.md](docs/SHELL-EXTENSION-DESIGN.md)) |

스택: .NET 10, [Avalonia](https://avaloniaui.net/) 11.3, [ZstdSharp.Port](https://github.com/oleg-st/ZstdSharp)(zstd의 C# 포팅, 네이티브 DLL 없음), `System.Formats.Tar`(PAX 형식). zstd나 tar 외부 프로그램은 호출하지 않습니다.

## 라이선스

[MIT](LICENSE). 포함된 오픈소스의 라이선스 원문은 프로그램의 정보 창(제목 표시줄 우클릭 → "WinZstdFirst 정보")과 `src/WinZstdFirst.App/Licenses/`에서 볼 수 있습니다.
