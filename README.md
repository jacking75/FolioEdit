**한국어** · [English](README_eng.md)

<p align="center">
  <img src="docs/icon.png" width="88" height="88" alt="FolioEdit 아이콘">
</p>

# FolioEdit

Windows용 텍스트·Markdown·HTML 편집기다. 원문을 고치면서 옆에서 결과를 확인하고, 다음 실행 때 저장하지 않은 초안과 탭을 복원할 수 있다.

![Markdown 원문과 표, 목록, 링크가 렌더링된 미리보기](docs/markdown.png)

## 시작하기

1. Windows 11 x64에 [.NET 11 데스크톱 런타임(x64)](https://dotnet.microsoft.com/download/dotnet/11.0)을 설치한다. 미리보기에는 Microsoft Edge WebView2 런타임도 필요하다.
2. [Releases](https://github.com/jacking75/FolioEdit/releases)에서 받은 파일의 압축을 풀고 `FolioEdit.exe`를 실행한다.
3. `Ctrl+O`로 Markdown 파일을 열고 상단 **미리보기**를 누른다. 왼쪽 원문을 수정하면 저장 전에도 오른쪽에 반영된다. `Ctrl+S`로 저장한다.

위 화면을 따라 하려면 [예제 폴더](docs/examples)의 세 파일을 같은 폴더에 두고 [업데이트 노트.md](docs/examples/업데이트%20노트.md)를 연다. 미리보기에서 **겨울 축제 안내**를 클릭하면 아래 HTML 문서가 열린다.

## HTML 보기와 편집

`.html`과 `.htm` 파일은 뷰어로 열린다. 탭 아래 **원문 편집**을 누르면 코드를 수정할 수 있다. 화면처럼 보려면 원문에서 **미리보기 ▾ → 원문과 미리보기 나란히**를 선택한다.

![축제.html 원문과 로컬 스타일시트를 적용한 HTML 뷰어](docs/html.png)

문서 폴더의 CSS와 이미지를 표시한다. 스크립트 실행과 원격 리소스 로딩은 차단한다.

## 링크와 여러 창

- **웹 링크**를 원문이나 HTML 뷰어에서 클릭하면 확인 후 기본 브라우저로 연다. Markdown 미리보기에서는 클릭 즉시 연다.
- **새 창**은 `Ctrl+Shift+N`으로 열거나 실행 파일을 다시 실행한다. 같은 파일이 다른 창에서 변경되면 저장 전에 알려 준다. 두 버전을 모두 남기려면 **다른 이름으로 저장**을 선택한다.
- **세션 복구**는 창 번호별로 작동한다. 모든 창을 닫은 뒤 두 번째 창의 초안을 보려면 앱을 실행하고 새 창을 한 번 더 연다.
- **Google Drive** 메뉴에서 로그인한 뒤 문서를 열거나 사본을 저장한다. 로그인 상태도 창 번호별로 유지된다.

<details>
<summary>자주 쓰는 단축키</summary>

| 동작 | 키 |
|---|---|
| 새 문서 / 열기 / 저장 | `Ctrl+N` / `Ctrl+O` / `Ctrl+S` |
| 다른 이름으로 저장 / 모두 저장 | `Ctrl+Shift+S` / `Ctrl+Alt+S` |
| 탭 닫기 / 탭 전환 / 분할 창 전환 | `Ctrl+W` / `Ctrl+Tab` / `F6` |
| 찾기 / 바꾸기 / 줄 이동 | `Ctrl+F` / `Ctrl+H` / `Ctrl+G` |
| 다음 / 이전 찾기 | `F3` / `Shift+F3` |
| 줄 복제 / 줄 삭제 / 줄 이동 | `Ctrl+D` / `Ctrl+Shift+K` / `Alt+↑↓` |
| Markdown 굵게 / 기울임 / 링크 / 코드 | `Ctrl+B` / `Ctrl+I` / `Ctrl+K` / `Ctrl+E` |
| 확대 / 축소 / 원래 크기 | `Ctrl+=` / `Ctrl+-` / `Ctrl+0` |

</details>

## 빌드와 데이터 위치

.NET 11 SDK로 저장소 루트에서 실행한다.

```powershell
dotnet build FolioEdit.slnx -c Release
dotnet test tests/FolioEdit.Core.Tests -c Release --no-build
```

빌드 결과는 `bin\Release\FolioEdit.exe` 한 파일이다. 실행 PC에 설치된 .NET을 사용한다.

설정과 초안은 `%LOCALAPPDATA%\FolioEdit`에 저장한다. 추가 창은 하위 폴더 `Instances\2`, `Instances\3` 등을 사용한다. 환경 변수 `FOLIOEDIT_DATA`로 기본 폴더를 바꿀 수 있다.

Google Drive 연동에는 Google OAuth 데스크톱 앱 설정이 필요하다. 개인용 설정은 기본 데이터 폴더에 `drive-client.json`으로 둔다. `src/FolioEdit/drive-client.json`은 Git에서 제외되지만, 빌드할 때 이 파일이 있으면 앱에 포함되어 배포본을 받은 사람도 설정을 읽을 수 있다.

[MIT 라이선스](LICENSE) · [개인정보처리방침](PRIVACY.md)
