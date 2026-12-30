# CLAUDE.md

This file provides guidance to Claude Code (claude.ai/code) when working with code in this repository.

## 목표

Windows에서 `.tar.zst`를 **임시 파일 없이 메모리 스트림만으로** 압축/해제하는 프로그램. Zstandard(`.tar.zst`)만 다룬다. zip/7z/rar 등은 범위 밖.

## 기술 스택 및 제약

- **.NET 10으로 개발한다** (특별한 언급이 없는 한). 2026-12-30에 .NET 9에서 옮겼다. 대상 프레임워크는 `Directory.Build.props`의 `TargetFramework`, SDK는 `global.json`(10.0.x로 고정)에 적혀 있다.
  - VS 2022와 VS 2026 어느 쪽에서도 빌드된다(셸 확장 DLL은 설치된 VS의 기본 도구 집합을 쓴다).
- GUI: **Avalonia 11.3**. zstd: **ZstdSharp.Port**(순수 C# 포팅, 네이티브 DLL 없음). tar: `System.Formats.Tar`(PAX).
- zstd/tar 외부 CLI를 호출하지 않는다.
- **UI와 코어를 분리한다.** `WinZstdFirst.Core`는 Avalonia를 참조하지 않는다.
- `WinZstdFirst.App`만 Windows 전용 대상(`net10.0-windows10.0.17763.0`)이다(Windows 알림 API). csproj가 `Directory.Build.props`의 값 뒤에 `-windows...`를 붙인다.
- 사용자에게 하는 말, 코드 주석, 문서는 **한국어**로 쓴다.
- 기획에 없어서 임의로 정한 사항은 `docs/DECISIONS.md`에 기록하고 사용자에게 알린다.

## Commands

```powershell
dotnet build WinZstdFirst.sln
dotnet test tests\WinZstdFirst.Core.Tests
dotnet test tests\WinZstdFirst.Core.Tests --filter "FullyQualifiedName~Skipping_tiny_entries"   # 단일 테스트
dotnet run --project src\WinZstdFirst.App                                                    # 메인 창
dotnet publish src\WinZstdFirst.App -p:PublishProfile=SingleExe                              # 단일 exe → publish\WinZstdFirst.exe
pwsh tools\build-shell.ps1                                                                   # 셸 확장 DLL(C++)만 빌드. 게시 프로필은 이것을 알아서 부른다
pwsh tools\check-lang.ps1                                                                    # 번역 누락 검사
src\WinZstdFirst.App\bin\Debug\net10.0-windows10.0.17763.0\WinZstdFirst.exe compress-quick "C:\경로\폴더"          # 우클릭 메뉴와 같은 실행
```

앱 실행 인자: `compress|compress-quick <경로...>`, `extract|extract-quick|open <아카이브>`, `register|unregister`. 동사 없이 경로만 주면 아카이브 1개는 열기, 그 외는 압축 창이 뜬다(`CommandLine.cs`). 동사 뒤 옵션(셸 확장 DLL이 쓴다): `--to <폴더>`(결과를 놓을 폴더), `--subfolder`(`extract-quick --to`에서 이름 폴더를 만든다), `--paths-from-pipe <이름>`(경로 목록을 파이프에서 읽는다).

## 구조

- `src/WinZstdFirst.Core` — UI 없는 라이브러리
  - `TarZstArchive`: 유일한 진입점(`CompressAsync`/`ExtractAsync`/`ListAsync`). 스트림 파이프라인:
    - 압축: 파일 → `TarWriter` → `CompressionStream`(zstd) → 출력 파일
    - 해제: 입력 → `DecompressionStream` → `TarReader` → 파일
  - 오류는 모두 `ArchiveException`(`Kind` + 한국어 메시지)으로 바꿔 던진다. 취소만 `OperationCanceledException`이다. UI는 `ex.Message`를 그대로 보여준다.
  - 해제 중 파일 충돌은 `ConflictHandler`, 압축 중 읽을 수 없는 파일은 `UnreadableHandler` 콜백으로 UI에 묻는다(작업 스레드에서 호출됨).
  - `EntryPathSanitizer`: tar 엔트리 이름을 안전한 Windows 상대 경로로 바꾼다(`..` 탈출 차단, 예약 이름, 금지 문자 처리).
  - 일반 `.zst`(tar 아님)도 푼다. `OpenDecompressed`가 앞 512바이트로 tar인지 판별하고(`LooksLikeTar`), 읽은 부분은 `PrefixStream`으로 다시 붙인다. `DetectKind`로 밖에서도 물을 수 있다.
  - `ArchiveNaming`: 빠른 압축/해제 이름 규칙, 복합 확장자(`.tar.zst`), `이름 (2)` 고유 경로.
- `src/WinZstdFirst.App` — Avalonia UI (exe 이름 `WinZstdFirst.exe`)
  - `Program.Main`: Avalonia를 시작하기 **전에** `SingleInstanceCollector`(Mutex + 이름 있는 파이프)로 탐색기 다중 선택 프로세스들의 경로를 하나로 모은다.
  - `Operations`: UI 흐름(빠른 압축/해제 등)을 `ArchiveOperation` 대리자로 정의한다. `ProgressWindow`가 이를 `Task.Run`으로 실행한다. 작업 안의 대화상자는 `OperationContext`가 UI 스레드로 넘겨서 띄운다.
  - `ShellIntegration`: HKCU 레지스트리에 우클릭 메뉴를 등록/해제한다. 압축 메뉴와 우클릭 드래그 앤 드롭 메뉴는 셸 확장 DLL로, 풀기·내용 보기는 verb로 등록한다. DLL은 exe 안의 리소스(`WinZstdShell.dll`)를 `%LOCALAPPDATA%\WinZstdFirst\WinZstdShell.<해시>.dll`로 꺼내 쓴다. DLL을 등록하지 못하면 압축 메뉴도 verb로 등록한다(대비책). 설계와 결정은 `docs/SHELL-EXTENSION-DESIGN.md`.
  - `ShellPipe`: 셸 확장 DLL이 이름 있는 파이프로 넘기는 경로 목록을 읽는다. 이때는 `SingleInstanceCollector`를 거치지 않는다(verb 대비책에서만 쓴다).
  - `Notifier`: 진행 창이 자동으로 닫힐 때 띄우는 Windows 알림. 알림용 레지스트리 등록과 아이콘 파일은 우클릭 메뉴를 [해제]할 때 함께 지운다(`ShellIntegration.Unregister` → `Notifier.Unregister`). 작업은 기본으로 낮은 우선순위("보통 이하")로 시작하고, 진행 창의 '작업 우선 순위 높게'를 켜면 "보통"이 된다. 이 선택은 저장하지 않는다(작업마다 꺼진 상태로 시작).
  - 다국어: 사용자에게 보이는 문자열은 한국어 원문을 키로 `L.T("...")`(코드, `WinZstdFirst.Core.L`) 또는 `{l:T '...'}`(XAML)로 쓴다. 번역은 `Lang/<언어>.json`이 exe에 리소스로 들어가고 `Localization.Initialize()`가 읽는다. 문자열을 추가·수정하면 `Lang/en.json`도 고치고 `pwsh tools\check-lang.ps1`로 검사한다. 보간 문자열 대신 `L.T("… {0}", 값)`을 쓴다.
  - 아이콘: `Assets/app.ico`는 `tools/make-icon.ps1`로 만든다(BOM 있는 UTF-8로 저장해야 Windows PowerShell에서 돈다).
  - 정보 창: `SystemMenu`가 모든 창의 제목 표시줄 우클릭 메뉴에 "정보"를 넣고(Win32 API), `AboutWindow`가 버전(`Directory.Build.props`의 `Version`)과 라이선스 원문(`Licenses/*.txt`, exe에 리소스로 들어간다. 첫 줄이 목록의 이름)을 보여준다. 이 프로그램의 라이선스는 MIT이고 저장소 루트의 `LICENSE`가 목록 맨 앞에 나온다(저작권 줄은 `Directory.Build.props`의 `Copyright`와 같게 둔다). 패키지를 추가하거나 버전을 올리면 `Licenses/`도 고친다.
  - 창: `MainWindow`(홈), `CompressWindow`, `ExtractWindow`, `ExplorerWindow`(내용 보기), `ProgressWindow`, `Views/Dialogs.cs`(코드로 만드는 대화상자)
- `src/WinZstdFirst.Shell` — 탐색기 셸 확장 DLL(**C++**, `WinZstdShell.dll`, x64). **`WinZstdFirst.sln`에 넣지 않는다**(`dotnet build`가 `.vcxproj`를 빌드하지 못한다). `tools\build-shell.ps1`이 VS의 MSBuild로 빌드한다.
  - 탐색기 프로세스 안에서 돈다. 경로 읽기, 메뉴 넣기, exe 실행만 한다. 압축·해제 코드를 넣지 않는다.
  - CLSID 2개, 설정 키(`HKCU\Software\WinZstdFirst\Shell`), 메뉴 값 이름은 `WinZstdShell.cpp`와 `ShellIntegration.cs`에 똑같이 적혀 있다. 한쪽을 고치면 다른 쪽도 고친다.
  - 빌드된 DLL(`bin\x64\Release\WinZstdShell.dll`)이 있으면 App을 빌드할 때 exe에 리소스로 들어간다(csproj의 `IncludeShellDll`). 없으면 그 exe의 [등록]은 verb 방식으로 등록한다.
- `tests/WinZstdFirst.Core.Tests` — xUnit. 실제 임시 폴더(`TempDir`)로 왕복, 일반 .zst, 손상, 충돌, 읽을 수 없는 파일, 악성 엔트리, 긴 경로를 검증한다.

## 주의할 점

- **`TarReader` 버그(.NET 9에서 발견, .NET 10에서 고쳐졌는지는 확인하지 않았다)**: 탐색 불가능한 스트림(zstd)에서 엔트리 데이터를 읽지 않고 다음 엔트리로 넘어가면, 데이터가 1바이트인 경우 헤더 위치가 어긋난다. 그래서 `TarZstArchive`는 다음 엔트리로 가기 전에 항상 `DrainAsync`로 남은 데이터를 직접 읽어 버린다. 이 처리를 지우지 말 것(회귀 테스트: `Skipping_tiny_entries_works`).
- **zstd 체크섬은 스트림을 끝까지 읽어야 검증된다.** `TarReader`는 tar 끝 표시에서 읽기를 멈추므로, 풀기와 목록 읽기는 그 뒤에 `VerifyToEndAsync`로 남은 스트림을 마저 읽는다. 이 처리를 지우면 손상된 아카이브가 오류 없이 풀린다(회귀 테스트: `Damaged_content_is_detected_by_checksum`). 기존 파일을 덮어쓸 때는 그 전에 아카이브를 한 번 따로 검사한다(`VerifyBeforeOverwriteAsync`, 작업마다 첫 덮어쓰기 직전에 한 번). 결정은 `docs/DECISIONS.md` 4-3a, 4-3b.
- `TarWriter`는 엔트리 데이터 스트림의 `Length`가 필요하다. 그래서 진행률용 `CountingReadStream`은 Seek/Length를 원본 스트림에 그대로 넘긴다.
- 무거운 동기 작업(파일 목록 수집 등)은 UI 스레드에서 돌리지 않는다(`Task.Run`). `ExtractAsync`와 `CompressAsync`도 여기에 든다: 해제는 파일을 동기로 쓰고, 압축은 `HandoffStream`의 대기열이 차면 호출한 스레드가 기다린다.
- 항목마다 여는 `FileStream`에 큰 버퍼를 주지 않는다(`PerEntryFileBufferSize = 0`). 열 때마다 그 크기의 배열을 새로 만든다. 성능 결정과 측정값은 `docs/DECISIONS.md` 8절.
- **암호화는 범위 밖이다.** tar.zst 표준에 암호화가 생기기 전까지 기획하지 않는다(자체 형식 WZE는 삭제했다).
- `Progress<T>`는 UI 스레드에서 만들어야 콜백이 UI 스레드로 온다.
- **셸 확장 DLL의 버그는 탐색기를 죽인다.** COM 함수 밖으로 예외를 내보내지 않고, 오래 걸리는 호출을 하지 않는다. 탐색기는 한 번 로드한 DLL을 놓지 않으므로, 고친 DLL을 탐색기에서 확인하려면 다시 [등록]한다(내용이 바뀌면 새 파일 이름으로 꺼내진다).
- 셸 확장 DLL은 CRT를 정적으로 링크한다(`/MT`). `/MD`로 바꾸면 VC++ 재배포 패키지가 없는 PC에서 메뉴가 조용히 사라진다.
- ARM64 Windows는 고려하지 않는다. ARM64를 위한 코드를 넣지 않는다.
