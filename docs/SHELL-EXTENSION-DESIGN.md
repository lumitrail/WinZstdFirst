# COM 셸 확장 설계안

상태: **설계만 함. 구현은 나중.** (2026-12-29 작성)

목표는 두 가지다.

1. **우클릭 드래그 앤 드롭 메뉴**: 파일을 오른쪽 버튼으로 끌어다 폴더에 놓으면 "여기에 압축", "여기에 풀기"가 나온다.
2. **여러 항목 선택 시 0.7초 대기 제거**: 지금은 탐색기가 항목마다 프로세스를 하나씩 띄워서, 먼저 뜬 프로세스가 나머지를 기다려야 한다.

Windows 11 최상위 메뉴는 같은 기술 위에 서명·패키징이 더 필요해서 [마지막 절](#7-windows-11-최상위-메뉴-별도-단계)에 따로 적는다.

## 1. 지금 방식과 무엇이 다른가

지금은 **레지스트리 verb** 방식이다. 레지스트리에 "이 메뉴를 누르면 이 명령줄을 실행하라"고 적어 두면 탐색기가 알아서 메뉴를 그리고 exe를 실행한다. 우리 코드는 탐색기 안에서 돌지 않는다.

**셸 확장**은 탐색기가 우리 DLL을 자기 프로세스 안에 불러들여서 "메뉴에 뭘 넣을래?", "이 항목이 눌렸어"라고 직접 물어보는 방식이다.

| | 레지스트리 verb (지금) | 셸 확장 DLL |
|---|---|---|
| 우리 코드가 도는 곳 | 별도 프로세스(exe) | **탐색기 프로세스 안** |
| 일반 우클릭 메뉴 | 가능 | 가능 |
| 우클릭 드래그 앤 드롭 메뉴 | **불가능** | 가능 |
| 여러 항목 선택 | 항목마다 exe 실행 → 모아야 함 | **선택 목록 전체를 한 번에 받음** |
| 상황에 따라 메뉴 바꾸기 | 거의 불가능 | 가능(예: 압축 파일일 때만 "풀기") |
| 관리자 권한 | 불필요(HKCU) | 불필요(HKCU) |
| 버그가 나면 | 우리 exe만 죽음 | **탐색기가 죽을 수 있음** |
| 배포 파일 | exe 하나 | exe + DLL |

마지막 두 줄이 이 작업의 비용이다.

## 2. 알아야 할 개념

- **COM**: Windows에서 프로세스·언어가 달라도 객체를 주고받게 해 주는 규약이다. 객체는 **인터페이스**(함수 포인터 표)로만 다룬다. 모든 인터페이스는 `IUnknown`(참조 횟수 관리 + 다른 인터페이스 묻기)에서 시작한다.
- **CLSID**: COM 클래스의 고유 번호(GUID). 레지스트리에 "이 CLSID는 이 DLL에 있다"고 적는다.
- **인프로세스 서버**: 호출하는 프로세스 안에 로드되는 DLL 형태의 COM 서버. 셸 확장은 전부 이것이다.
- DLL이 내보내야 하는 함수는 둘이다.
  - `DllGetClassObject`: "이 CLSID의 객체를 만드는 공장(`IClassFactory`)을 달라"는 요청에 답한다.
  - `DllCanUnloadNow`: "이제 DLL을 내려도 되나?"에 답한다(살아 있는 객체가 없으면 예).

우리가 구현할 인터페이스는 둘이다.

| 인터페이스 | 함수 | 하는 일 |
|---|---|---|
| `IShellExtInit` | `Initialize(pidlFolder, dataObject, hkeyProgID)` | 탐색기가 **무엇을 골랐는지** 알려준다. `dataObject`에서 선택한 경로 목록(`CF_HDROP`)을 꺼낸다. 드래그 앤 드롭일 때는 `pidlFolder`가 **놓은 폴더**다. |
| `IContextMenu` | `QueryContextMenu(hmenu, index, idFirst, idLast, flags)` | 메뉴에 우리 항목을 끼워 넣는다. |
| | `InvokeCommand(info)` | 우리 항목이 눌렸다. 어느 항목인지 보고 실행한다. |
| | `GetCommandString(...)` | 도움말 문자열. 거의 빈 구현이면 된다. |

## 3. 동작 흐름

```
사용자: 파일 3개를 오른쪽 버튼으로 끌어 D:\Backup 폴더에 놓음
   │
탐색기: 레지스트리 Directory\shellex\DragDropHandlers 아래의 CLSID를 읽음
   │  → InprocServer32에 적힌 WinZstdShell.dll을 로드
   │  → DllGetClassObject → IClassFactory.CreateInstance
   ▼
IShellExtInit.Initialize(놓은 폴더 = D:\Backup, 끌어온 항목 = 파일 3개)
   │  경로 목록과 대상 폴더를 객체에 저장만 한다
   ▼
IContextMenu.QueryContextMenu
   │  "여기에 tar.zst로 압축", "여기에 압축..." 추가
   │  (끌어온 것이 .tar.zst 하나면 "여기에 풀기", "이름 폴더에 풀기")
   ▼
사용자가 항목을 누름 → IContextMenu.InvokeCommand
   │  WinZstdFirst.exe를 **한 번** 실행하고 경로 목록 전체를 넘김
   ▼
WinZstdFirst.exe: 평소처럼 진행 창을 띄우고 작업
```

핵심은 **DLL은 메뉴를 그리고 exe를 띄우는 일만 한다**는 것이다. 압축·해제는 전부 지금의 exe가 한다.

### 0.7초 대기가 없어지는 이유

`Initialize`가 선택 목록 **전체**를 한 번에 주기 때문이다. 일반 우클릭 메뉴도 verb 대신 같은 DLL(`ContextMenuHandlers`)로 바꾸면, exe는 한 번만 실행되고 `SingleInstanceCollector`(Mutex + 파이프로 모으기)는 필요 없어진다.

### 경로 목록을 exe에 넘기는 방법

명령줄은 약 32,000자 제한이 있어서 수백 개를 고르면 넘친다. 후보는 셋이다.

| 방법 | 평가 |
|---|---|
| 명령줄 인자 | 간단하지만 길이 제한에 걸린다. |
| 임시 파일에 목록을 쓰고 경로만 넘김 | 간단하지만 이 프로젝트의 "임시 파일 없이" 취지와 어긋난다. |
| **이름 있는 파이프** | DLL이 파이프를 만들고 exe를 `--paths-from-pipe <이름>`으로 실행한다. exe의 파이프 읽기 코드는 이미 있다. **권장.** |

## 4. 무엇으로 만들 것인가

| 선택지 | 장점 | 단점 |
|---|---|---|
| **C# + Native AOT** | 언어가 하나로 유지된다. .NET 런타임을 탐색기에 올리지 않는다(런타임 없이 도는 네이티브 DLL로 컴파일됨). | COM 인프로세스 서버를 AOT로 만드는 예제가 적다. `DllGetClassObject`를 `[UnmanagedCallersOnly]`로 내보내고 `IClassFactory`를 직접 구현해야 한다. DLL이 2MB 안팎. |
| C++ | 셸 확장의 표준 방식. 자료가 가장 많고 DLL이 100KB대. | 언어·빌드 도구가 하나 더 생긴다(VS의 C++ 워크로드 필요). |
| 일반 .NET DLL(comhost) | 가장 쉽다. | **탐색기 안에 .NET 런타임이 통째로 올라간다.** 탐색기 시작이 느려지고 메모리를 차지한다. 하지 않는다. |

**권장: C# Native AOT로 시작하고, COM 연결부에서 막히면 C++로 바꾼다.** 어느 쪽이든 DLL이 하는 일이 작아서(경로 읽기, 메뉴 넣기, exe 실행) 다시 쓰는 비용이 크지 않다.

C#으로 할 때 쓰는 것:
- `[GeneratedComInterface]` / `[GeneratedComClass]` (.NET 8 이상): 인터페이스 정의에서 COM 연결 코드를 컴파일 때 만들어 준다. AOT와 호환된다.
- 프로젝트 설정 `PublishAot=true`, `OutputType=Library` → 네이티브 DLL이 나온다.

## 5. 등록 (관리자 권한 없이, HKCU)

```
HKCU\Software\Classes\CLSID\{우리-GUID}
    (기본값) = "WinZstdFirst Shell Extension"
    InprocServer32
        (기본값)       = "C:\...\WinZstdShell.dll"
        ThreadingModel = "Apartment"

; 우클릭 드래그 앤 드롭 (놓는 대상이 폴더/드라이브일 때)
HKCU\Software\Classes\Directory\shellex\DragDropHandlers\WinZstdFirst = "{우리-GUID}"
HKCU\Software\Classes\Drive\shellex\DragDropHandlers\WinZstdFirst     = "{우리-GUID}"

; 일반 우클릭 (verb를 대체할 때)
HKCU\Software\Classes\*\shellex\ContextMenuHandlers\WinZstdFirst         = "{우리-GUID}"
HKCU\Software\Classes\Directory\shellex\ContextMenuHandlers\WinZstdFirst = "{우리-GUID}"
```

지금의 `ShellIntegration.Register/Unregister`에 이 키들을 더하면 된다. 메인 창의 [등록]/[해제] 버튼은 그대로 쓴다.

## 6. 배포와 주의할 점

### 단일 exe와 함께 배포하기

DLL은 탐색기가 직접 로드하므로 **디스크에 실제 파일로 있어야 한다.** exe 안에만 있으면 안 된다.

- DLL을 exe 안에 리소스로 넣어 두고, [등록]을 누를 때 `%LOCALAPPDATA%\WinZstdFirst\WinZstdShell.<버전>.dll`로 꺼낸 뒤 그 경로를 등록한다. 사용자가 받는 파일은 여전히 exe 하나다.
- **파일 이름에 버전을 넣는 이유**: 탐색기가 DLL을 잡고 있으면 덮어쓸 수 없다. 새 버전은 새 이름으로 쓰고 레지스트리만 바꾸면, 탐색기를 다시 시작하지 않아도 다음부터 새 DLL이 쓰인다. 예전 파일은 다음 등록 때 지운다.
- [해제]는 레지스트리를 지우고, DLL 파일은 지울 수 있으면 지운다(탐색기가 잡고 있으면 다음 기회에).
- x64 DLL만 만든다. ARM64 Windows를 지원하려면 ARM64 DLL이 따로 필요하다.

### 탐색기 안에서 지킬 것

DLL의 버그는 탐색기를 죽인다. 그래서 규칙이 있다.

- **일을 하지 않는다.** 경로 읽기, 메뉴 넣기, exe 실행만 한다. 파일을 열거나 압축 파일을 들여다보지 않는다(확장자만 본다).
- **예외를 밖으로 내보내지 않는다.** 모든 COM 함수는 전체를 `try/catch`로 감싸고 실패 코드(`HRESULT`)를 돌려준다.
- **오래 걸리는 호출을 하지 않는다.** `QueryContextMenu`는 우클릭할 때마다 불린다. 느리면 모든 우클릭이 느려진다.
- 전역 상태를 두지 않는다. 객체 하나는 우클릭 한 번 동안만 산다.

### exe 쪽에서 바뀌는 것

- 새 인자: `--paths-from-pipe <이름>`(경로 목록을 파이프로 받기), `--to <폴더>`(결과를 놓을 폴더. 드래그 앤 드롭의 "여기에"가 이것이다).
- 지금의 빠른 압축은 결과를 원본 옆에 두고, 빠른 해제는 압축 파일 옆에 둔다. `--to`가 있으면 그 폴더에 둔다.
- 일반 우클릭까지 DLL로 바꾸면 `SingleInstanceCollector`와 verb 등록 코드를 지울 수 있다. 다만 DLL 등록에 실패했을 때의 대비책으로 verb 방식을 남겨 둘지는 그때 정한다.

### 드래그 앤 드롭 메뉴 항목(안)

| 끌어온 것 | 메뉴 항목 | exe 실행 |
|---|---|---|
| 파일/폴더(아무거나) | 여기에 tar.zst로 압축 | `compress-quick --to <놓은 폴더>` |
| | 여기에 압축... | `compress --to <놓은 폴더>` (옵션 창) |
| 압축 파일(`.zst`/`.tzst`) 1개 | 여기에 풀기 | `extract-quick --to <놓은 폴더>` (폴더 안 만듦) |
| | 여기에 풀기 (이름 폴더) | `extract-quick --to <놓은 폴더> --subfolder` |

### 개발·디버깅 방법

- 탐색기는 한 번 로드한 DLL을 놓지 않는다. 다시 빌드하려면 탐색기를 재시작해야 한다(작업 관리자에서 "Windows 탐색기" → 다시 시작).
- 디버거는 `explorer.exe`에 붙인다. 중단점에 걸리면 바탕 화면 전체가 멈추므로 **가상 머신이나 Windows 샌드박스에서 하는 것이 안전하다.**
- 탐색기가 계속 죽으면: `reg delete`로 `InprocServer32` 키를 지우면 DLL이 더 이상 로드되지 않는다. 이 복구 명령을 README에 적어 둔다.

## 7. Windows 11 최상위 메뉴 (별도 단계)

Windows 11의 새 우클릭 메뉴(최상위)는 `IContextMenu`를 보여주지 않는다. 조건이 둘 더 있다.

1. 인터페이스가 `IExplorerCommand`여야 한다(메뉴를 직접 그리지 않고 "제목·아이콘·하위 항목"을 알려주는 방식).
2. 앱에 **패키지 신원**이 있어야 한다. MSIX로 설치하거나, exe는 그대로 두고 신원만 주는 **sparse package**를 등록해야 한다. 둘 다 **코드 서명 인증서**가 필요하다(자체 서명은 사용자가 인증서를 직접 신뢰해야 해서 배포용으로 못 쓴다).

즉 1~6절의 DLL을 만들어도 Windows 11에서는 여전히 "더 많은 옵션 표시" 안에 나온다. 단, **우클릭 드래그 앤 드롭 메뉴는 Windows 11에서도 고전 메뉴 그대로라서** 1~6절만으로 바로 보인다.

## 8. 작업 순서(안)

1. 빈 셸 확장 DLL: 등록하면 드래그 앤 드롭 메뉴에 "테스트" 항목 하나가 나오는 것까지. (COM 연결부가 가장 어렵다. 여기서 C#/C++를 확정한다.)
2. `Initialize`에서 경로 목록과 대상 폴더 읽기, 메뉴 항목 4개.
3. exe에 `--to`, `--paths-from-pipe` 추가. DLL이 exe를 실행.
4. [등록]/[해제]에 DLL 꺼내기·등록·정리 추가. 단일 exe에 DLL 포함.
5. (선택) 일반 우클릭도 DLL로 옮기고 0.7초 대기 제거.
6. (별도) Windows 11 최상위 메뉴: `IExplorerCommand` + sparse package + 서명.

## 9. 미리 정해야 할 것

- C# Native AOT로 갈지 C++로 갈지 (권장: AOT로 시작)
- 일반 우클릭까지 DLL로 옮길지, 드래그 앤 드롭만 DLL로 할지 (권장: 드래그 앤 드롭 먼저, 안정되면 일반 우클릭)
- DLL 등록에 실패했을 때 verb 방식을 대비책으로 남길지
- 코드 서명 인증서를 살지 (Windows 11 최상위 메뉴를 할 때만 필요)
