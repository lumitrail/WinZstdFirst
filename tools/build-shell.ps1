# 탐색기 셸 확장 DLL(C++)을 빌드한다.
#   pwsh tools\build-shell.ps1            → src\WinZstdFirst.Shell\bin\x64\Release\WinZstdShell.dll
#   pwsh tools\build-shell.ps1 -Configuration Debug
# 게시 프로필(SingleExe)이 이 스크립트를 부른다. 빌드한 DLL은 그 뒤 App을 빌드할 때 exe 안에 리소스로 들어간다.
# VS의 "C++를 사용한 데스크톱 개발" 워크로드가 필요하다.
param([ValidateSet('Release', 'Debug')][string]$Configuration = 'Release')

$ErrorActionPreference = 'Stop'

$vswhere = Join-Path ${env:ProgramFiles(x86)} 'Microsoft Visual Studio\Installer\vswhere.exe'
if (-not (Test-Path $vswhere)) { throw 'Visual Studio를 찾지 못했습니다(vswhere.exe 없음).' }

$msbuild = & $vswhere -latest -products * -requires Microsoft.VisualStudio.Component.VC.Tools.x86.x64 `
    -find 'MSBuild\**\Bin\MSBuild.exe' | Select-Object -First 1
if (-not $msbuild) { throw 'C++ 빌드 도구가 설치된 Visual Studio를 찾지 못했습니다. "C++를 사용한 데스크톱 개발" 워크로드를 설치하세요.' }

# dotnet publish 안에서 불리면 dotnet이 넣어 둔 환경 변수가 VS의 MSBuild를 헷갈리게 한다. 지우고 실행한다.
foreach ($name in 'MSBuildSDKsPath', 'MSBuildExtensionsPath', 'MSBUILD_EXE_PATH', 'MSBuildLoadMicrosoftTargetsReadOnly', 'DOTNET_HOST_PATH') {
    Remove-Item "Env:$name" -ErrorAction SilentlyContinue
}

$project = Join-Path $PSScriptRoot '..\src\WinZstdFirst.Shell\WinZstdShell.vcxproj'
& $msbuild $project -nologo -verbosity:minimal -p:Configuration=$Configuration -p:Platform=x64
if ($LASTEXITCODE -ne 0) { throw "셸 확장 DLL 빌드 실패(종료 코드 $LASTEXITCODE)." }
