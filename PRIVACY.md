# FolioEdit 개인정보처리방침 / Privacy Policy

최종 수정: 2026-12-25

## 한국어

FolioEdit는 Windows용 오픈소스 문서 편집기입니다. 개발자는 사용자의 개인정보나 문서를 수집하지 않으며, 이를 받는 서버를 운영하지 않습니다.

- **문서와 초안**: 사용자가 연 문서, 미저장 초안, 세션 정보는 사용자 PC에만 저장됩니다. 저장 위치는 `%LOCALAPPDATA%\FolioEdit`이고, Microsoft Store에서 설치한 앱은 Windows가 관리하는 앱 전용 폴더(`%LOCALAPPDATA%\Packages` 아래)를 사용합니다.
- **Google Drive 연동(선택 기능)**: 사용자가 Google Drive 기능을 직접 사용할 때만 Google 계정에 연결합니다. 요청하는 권한은 `drive.file` 하나이며, 이 앱으로 만들었거나 사용자가 이 앱에서 직접 연 파일에만 접근합니다. 파일 내용은 사용자의 PC와 Google Drive 사이에서만 오가며, 개발자나 제3자에게 전송되지 않습니다.
- **로그인 정보**: Google이 발급한 인증 토큰은 Windows의 사용자 자격 증명 보호 기능(DPAPI)으로 암호화되어 사용자 PC에만 저장됩니다. 앱은 Google 계정 비밀번호를 받거나 저장하지 않습니다.
- **연결 해제**: 앱에서 로그아웃하거나 [Google 계정의 서드 파티 액세스 설정](https://myaccount.google.com/permissions)에서 FolioEdit의 접근 권한을 삭제할 수 있습니다. `%LOCALAPPDATA%\FolioEdit` 폴더를 지우면 PC에 저장된 데이터가 모두 삭제됩니다. Microsoft Store에서 설치한 앱은 제거할 때 데이터도 함께 삭제됩니다.
- **분석·광고**: 사용 통계 수집, 광고, 추적 기능이 없습니다.

FolioEdit의 Google API 사용은 제한적 사용 요건을 포함한 [Google API 서비스 사용자 데이터 정책](https://developers.google.com/terms/api-services-user-data-policy)을 따릅니다.

문의: 이 저장소의 [Issues](https://github.com/jacking75/FolioEdit/issues)

## English

FolioEdit is an open-source document editor for Windows. The developer does not collect personal information or documents and operates no server that receives them.

- **Documents and drafts**: Opened documents, unsaved drafts and session data are stored only on your PC, in `%LOCALAPPDATA%\FolioEdit`. The Microsoft Store version uses the app folder managed by Windows under `%LOCALAPPDATA%\Packages`.
- **Google Drive (optional)**: FolioEdit connects to your Google account only when you use the Google Drive feature. It requests a single scope, `drive.file`, which gives access only to files created with this app or files you explicitly open with it. File contents travel only between your PC and Google Drive and are never sent to the developer or any third party.
- **Sign-in data**: OAuth tokens issued by Google are encrypted with Windows DPAPI and stored only on your PC. The app never receives or stores your Google password.
- **Disconnecting**: Sign out in the app, or remove FolioEdit's access in your [Google Account third-party access settings](https://myaccount.google.com/permissions). Deleting the `%LOCALAPPDATA%\FolioEdit` folder removes all data stored on your PC. Uninstalling the Microsoft Store version also removes its data.
- **Analytics and ads**: None. There is no telemetry or tracking.

FolioEdit's use of information received from Google APIs adheres to the [Google API Services User Data Policy](https://developers.google.com/terms/api-services-user-data-policy), including the Limited Use requirements.

Contact: [Issues](https://github.com/jacking75/FolioEdit/issues) in this repository.
