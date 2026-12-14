<p align="center">
  <img src="docs/icon.png" width="128" height="128" alt="FolioEdit 아이콘">
</p>

# FolioEdit

Windows용 경량 문서 편집기입니다. 텍스트·Markdown·HTML 문서를 빠르게 열어 편집하고, 닫았다 다시 열어도 하던 작업을 그대로 이어갈 수 있습니다.

## 주요 기능

- **편집**: 화면 분할, 작업 탭, 찾기·바꾸기·줄 이동, 구문 강조
- **인코딩 보존**: UTF-8 / UTF-16 / CP949와 줄 끝 형식(CRLF·LF)을 그대로 유지
- **이어쓰기**: 저장하지 않은 내용과 화면 배치를 다음 실행 때 복구
- **미리보기**: Markdown 미리보기, 읽기 전용 HTML 뷰어
- **Google Drive**: Google 계정으로 로그인해 문서 열기·저장

## 설치

1. [Releases](https://github.com/jacking75/FolioEdit/releases)에서 `FolioEdit-<버전>-win-x64.zip`을 받아 압축을 풉니다.
2. `FolioEdit.exe`를 실행합니다.

**필요 환경**

- Windows 11 x64
- [.NET 11 데스크톱 런타임](https://dotnet.microsoft.com/download/dotnet/11.0)
- WebView2 런타임 (미리보기·HTML 보기용, Windows 11에 기본 포함)

## 단축키

| 동작 | 키 |
|---|---|
| 새 문서 / 열기 / 저장 | `Ctrl+N` / `Ctrl+O` / `Ctrl+S` |
| 다른 이름으로 저장 / 모두 저장 | `Ctrl+Shift+S` / `Ctrl+Alt+S` |
| 탭 닫기 / 탭 전환 / 분할 창 전환 | `Ctrl+W` / `Ctrl+Tab` / `F6` |
| 찾기 / 바꾸기 / 줄 이동 | `Ctrl+F` / `Ctrl+H` / `Ctrl+G` |
| 다음 / 이전 찾기 | `F3` / `Shift+F3` |
| 줄 복제 / 줄 삭제 / 줄 위·아래로 옮기기 | `Ctrl+D` / `Ctrl+Shift+K` / `Alt+↑↓` |
| Markdown 굵게 / 기울임 / 링크 / 코드 | `Ctrl+B` / `Ctrl+I` / `Ctrl+K` / `Ctrl+E` |
| 확대 / 축소 / 원래 크기 | `Ctrl+=` / `Ctrl+-` / `Ctrl+0` |

## 빌드

.NET 11 SDK가 필요합니다.

```powershell
dotnet build FolioEdit.slnx -c Release
dotnet test tests/FolioEdit.Core.Tests
```

Google Drive 연동을 쓰려면 Google OAuth 클라이언트 정보를 `src/FolioEdit/drive-client.json`에 두고 빌드합니다. 이 파일은 저장소에 포함되지 않습니다.

## 데이터 위치

설정과 복구 데이터는 `%LOCALAPPDATA%\FolioEdit`에 저장됩니다. 환경 변수 `FOLIOEDIT_DATA`로 위치를 바꿀 수 있습니다.

## 라이선스

[MIT](LICENSE) · [개인정보처리방침](PRIVACY.md)
