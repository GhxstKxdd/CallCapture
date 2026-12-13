# CallCapture

CallCapture is a lightweight Windows desktop recorder for manually capturing microphone input and Windows playback audio in one synchronized recording. It is designed to work alongside browser and desktop calling applications without integrating with an individual dialler.

## Current status

**Development build (0.1.0). Not validated for workplace or production use.** Audio device, call-platform, Windows 10/11, interruption recovery, and installer testing are still required before a GM evaluation release. Do not describe this build as production-ready.

Download the current development installer from [GitHub Releases](https://github.com/GhxstKxdd/CallCapture/releases).

## What is implemented

- WPF desktop interface with a visible recording state, timer, and recording history.
- Recording history can play saved MP3s and recovery WAVs in the app.
- Manual start and stop; captures the default Windows microphone and default playback endpoint through WASAPI loopback.
- Resamples and mixes both audio feeds into a temporary local WAV, then encodes to MP3 using Windows Media Foundation.
- Date, time, and workstation-based filenames and local folder organization.
- Optional direct Google Drive upload after a user connects an account and selects a destination folder. Local files remain in place. The selected folder can be in My Drive or a company Shared Drive.
- Google sign-in uses the installed-app OAuth flow with PKCE and Google's Drive Picker. The app requests only `drive.file`, and protects refresh credentials with Windows DPAPI for the current Windows user.
- Capture interruptions retain a WAV recovery file and display an alert. A recovery file can contain gaps and must be reviewed before it is treated as a complete call recording.
- Self-contained x64 Windows publish and Inno Setup installer workflow.

## Build from source

Requirements: Windows 10/11 x64, .NET 10 SDK, and Inno Setup 6.

```powershell
dotnet restore
dotnet publish .\CallCapture.csproj -c Release -r win-x64 --self-contained true -p:PublishSingleFile=false -o publish
iscc .\installer\CallCapture.iss
```

The installer is written to `artifacts/`. The self-contained build includes the .NET runtime and does not require a separate .NET installation on target workstations.

## Local storage and Google Drive

The authoritative recording is written under `Documents\CallCapture\Recordings\Year\Month\Workstation`. After the user connects Google, selects a destination folder, and enables automatic upload, new MP3 recordings are uploaded directly to that folder. This supports a company Shared Drive when the signed-in account has permission to write there. The app retains the local copy. It does not upload older recordings automatically.

### Google OAuth setup (developer)

Create a Google Cloud project, enable the Google Drive API and Google Picker API, configure the OAuth consent screen, add the Google account you will use as a test user, and create an OAuth client of type **Desktop app**. The public Client ID for this CallCapture build is embedded in the app. On first connect, choose the OAuth client JSON downloaded from Cloud Console; CallCapture verifies the client ID and protects the client secret locally with Windows DPAPI. Never commit the JSON file or its secret to source control.

To build with the ID embedded:

```powershell
$env:CALLCAPTURE_GOOGLE_CLIENT_ID = "your-desktop-client-id"
dotnet publish .\CallCapture.csproj -c Release -r win-x64 --self-contained true -p:PublishSingleFile=false -o publish
```

The client ID is a public identifier for an installed app; never add user passwords or refresh tokens to source control. Users choose their account in Google's browser sign-in and grant consent. Google may show an unverified-app warning until the OAuth consent screen is verified. A Google Workspace administrator may also restrict access.

For forks, replace the embedded public Client ID with a client ID from your own Google Cloud project.

## Before the GM evaluation release

1. Build and launch on clean Windows 10 and Windows 11 machines.
2. Test the Astrum HS750 microphone and several playback devices.
3. Confirm both sides of a real test call are audible and synchronized in the resulting MP3.
4. Exercise microphone/playback device removal, disk-full behavior, app close, and Drive-folder offline/recovery cases.
5. Verify the installer, upgrade/uninstall behavior, permissions, and recording folder policy on office computers.
6. Review employee notice, call-recording consent, access controls, and retention policy with the organization before deployment.

## Roadmap

- [x] Working application skeleton and WASAPI capture implementation
- [ ] Audio capture tested on representative Windows/headset/call setups
- [ ] Windows installer validated on Windows 10/11
- [x] Source published and development installer attached to a GitHub prerelease
- [ ] GM evaluation release after test evidence and policy review
- [ ] Validate company Google sign-in, Shared Drive folder selection, and actual upload with an authorized company account
- [ ] Add upload retry/status history and verify token revocation/reconnect behavior
- [ ] Later: automatic app updates

## Recording notice

Recording is employee-initiated and indicated in the application. Organizations must provide appropriate notices, obtain any required consent, and set access and retention controls before using recordings. CallCapture does not provide legal advice or enforce an organization's recording policy.

