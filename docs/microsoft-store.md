# Microsoft Store 등록

FolioEdit는 MSIX 패키지로 Microsoft Store에 올린다. Store가 패키지에 서명하므로 코드 서명 인증서는 필요 없다. 패키지에 .NET 11 런타임이 들어 있어 사용자가 따로 설치할 것도 없다.

## 패키지 만들기

.NET 11 SDK, Windows SDK, `src\FolioEdit\drive-client.json`이 필요하다. 저장소 루트에서 실행한다.

```powershell
powershell -ExecutionPolicy Bypass -File tools\Build-StorePackage.ps1
```

`artifacts\msix\FolioEdit_<버전>.0_x64.msix`가 만들어진다. 버전은 [Directory.Build.props](../src/Directory.Build.props)의 `<Version>`이며, 업데이트할 때마다 올려야 한다. 아이콘을 바꿨다면 먼저 `tools\New-StoreAssets.ps1`로 로고를 다시 만든다.

개발자 모드를 켠 PC에서는 `-Register`를 붙여 시험 설치할 수 있다. 확인이 끝나면 `Get-AppxPackage jacking75.FolioEdit | Remove-AppxPackage`로 제거한다. 시험 설치본의 설정과 초안도 함께 지워진다.

## 제출 정보

| 항목 | 값 |
| --- | --- |
| Store ID | `9P9S8M5LJTDL` ([Partner Center](https://partner.microsoft.com/ko-kr/dashboard/products/9P9S8M5LJTDL/overview), [Store 페이지](https://apps.microsoft.com/detail/9P9S8M5LJTDL)) |
| 패키지 ID | `jacking75.FolioEdit` |
| 게시자 | `CN=E66A7C98-9426-41DB-9B55-AC993F05E1A3` (`jacking75`) |
| 가격 | 무료, 모든 시장 |
| 범주 | 생산성 |
| 개인정보처리방침 | `https://github.com/jacking75/FolioEdit/blob/main/PRIVACY.md` |
| 웹 사이트 | `https://github.com/jacking75/FolioEdit` |
| 지원 연락처 | `https://github.com/jacking75/FolioEdit/issues` |
| 저작권 | `© 2026 jacking75` |
| 연령 등급 | IARC 설문 전 항목 "아니요" → 3세 이상 |
| OneDrive 자동 백업 | 끔(초안은 PC에만 저장한다는 개인정보처리방침과 맞춤) |
| 스크린샷 | [packaging/msix/screenshots](../packaging/msix/screenshots) |

### 설명

```text
FolioEdit는 원문을 고치면서 옆에서 결과를 바로 확인하는 텍스트·Markdown·HTML 편집기입니다.

Markdown 문서를 쓰면 표, 목록, 링크가 어떻게 보이는지 저장하기 전에도 미리보기에 나타납니다. HTML 문서는 같은 폴더의 CSS와 이미지를 적용해 보여 주고, 원문과 화면을 나란히 두고 고칠 수 있습니다.

• 저장하지 않은 초안과 열어 둔 탭을 다음 실행 때 복원합니다.
• 화면을 나눠 여러 문서를 함께 보고, 작업 공간별로 탭을 묶어 둡니다.
• 다른 프로그램이나 다른 창에서 파일이 바뀌면 덮어쓰기 전에 알려 줍니다.
• 원하면 Google Drive에 문서를 저장하고, FolioEdit로 저장한 문서를 다시 열 수 있습니다.

HTML 뷰어는 스크립트 실행과 원격 리소스 로딩을 차단합니다. 광고와 사용 통계 수집이 없으며, Google Drive를 쓰지 않으면 계정도 필요 없습니다.
```

### 제품 기능

```text
Markdown 원문과 미리보기를 나란히 보며 편집
로컬 CSS와 이미지를 적용하는 HTML 뷰어와 원문 편집
저장하지 않은 초안과 탭 복원
화면 분할, 작업 공간, 여러 창
코드 구문 강조, 찾기와 바꾸기, 인코딩과 줄 끝 형식 표시
밝은 테마와 어두운 테마
선택 기능: Google Drive 저장과 열기
```

### 검색어

`텍스트 편집기`, `마크다운`, `Markdown`, `HTML 편집기`, `메모장`, `미리보기`

### 인증 참고 사항

```text
FolioEdit is a text, Markdown and HTML editor. The user interface is in Korean. No account is required.

To test: start the app, press Ctrl+O and open a .md or .html file, then select "미리보기" (preview) in the toolbar. Edit the source text to see the preview update. Ctrl+S saves the file.

Google Drive is optional. It opens the default browser for Google sign-in and requests only the drive.file scope. All other features work without signing in.
```

### runFullTrust 사용 이유

```text
FolioEdit is a .NET Windows Forms desktop app packaged as MSIX. It needs full trust to run as a desktop process, to open and save text files at any location the user chooses, to watch those files for changes made by other programs, and to host the native Scintilla editor control and WebView2 preview.
```

## Store 설치본에서 달라지는 점

- 설정과 초안은 `%LOCALAPPDATA%\Packages\<패키지 패밀리 이름>\LocalState`에 저장된다. 앱을 제거하면 함께 지워지므로 필요한 초안은 먼저 파일로 저장한다. GitHub에서 받은 실행 파일의 데이터와 섞이지 않고, 옮겨 오지도 않는다.
- 탐색기의 **연결 프로그램**에 FolioEdit가 나온다. 대상 확장자는 [AppxManifest.xml](../packaging/msix/AppxManifest.xml)에 있다.
