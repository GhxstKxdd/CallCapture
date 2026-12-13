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
- Optional copy to a user-selected Google Drive for Desktop sync folder. Local files remain in place; the app only checks that the local folder is accessible. It cannot confirm that Google Drive has uploaded the file to the cloud.
- Google Drive setup requires Google Drive for Desktop to be installed and running, signed into the intended account. Choose a folder inside that account's Drive location and confirm it in the app. Drive for Desktop handles cloud sync; use its tray status to confirm upload completion.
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

The authoritative recording is written under `Documents\CallCapture\Recordings\Year\Month\Workstation`. If configured and available, the app copies the MP3 into the selected Google Drive for Desktop folder using the same year/month/workstation structure. It keeps the local copy. An inaccessible Drive folder does not block local recording.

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
- [ ] Later: richer Google Drive sync handling and automatic app updates

## Recording notice

Recording is employee-initiated and indicated in the application. Organizations must provide appropriate notices, obtain any required consent, and set access and retention controls before using recordings. CallCapture does not provide legal advice or enforce an organization's recording policy.
