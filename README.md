<div align="center">

![Bypass-Software Hero Banner](./docs/images/hero-banner.jpg)

> **Portable Windows desktop utility for screen sharing, local recording with playback, notification alerts, and optional ChatGPT composer.**

</div>

# Bypass Software

Bypass Software is a portable Windows app for screen sharing, local recording and playback, and notification testing. Its chat alert supports text, screenshot attachments, image previews, and switching between your own AI accounts.

## Download

1. Download [Bypass-Software.exe](https://github.com/ArthOfficial/Bypass-Software/releases/latest/download/Bypass-Software.exe).
2. For chat, download [codex.exe](https://github.com/ArthOfficial/Bypass-Software/releases/latest/download/codex.exe) to the same folder.
3. Open `Bypass-Software.exe`. The app starts the adjacent Codex runtime when you use chat.

These downloads are for 64-bit Windows with .NET Framework 4.8. Screen sharing, recording, and notifications work with the app executable alone.

## Run from a USB drive

1. Put the executables in the same folder on your USB drive. Run the app and approve **Portable storage** to save data in that folder. If Windows treats the drive as fixed storage, run `.\Bypass-Software.exe --portable` in PowerShell to open the prompt. The GitHub build uses standard Windows user permissions.
2. Open **Chat alert** and sign in through your browser with your own ChatGPT account. Your plan's usage limits apply. Screen sharing, recording, and notifications work without an AI account.
3. Close the app before ejecting the drive. Use the **same folder** on the next trusted PC to reuse your saved preferences and eligible sign-ins. OpenAI may ask you to sign in again if a session expires or is revoked.

Portable sign-ins live in the folder's `data` directory. They are separate from the executable. This mode does not encrypt the saved credentials at the file level. Use an encrypted USB drive and keep the folder private. Choose **No** at the portable storage prompt to keep sign-ins in your Windows profile instead.

## Capture, sharing, and chat

- **Share screen** starts a local viewer for the selected display. Only share the viewer link with your intended viewers on a trusted network. **Record** saves locally and **Play** opens the recording.
- **F9** toggles the chat alert. Use the floating eye or the tray menu if the shortcut is already reserved. The alert uses Windows' normal desktop window controls.
- A captured or pasted image stays in the draft until you press **Send**. You can attach several images and open thumbnails in the chat history. The gear opens your chat instructions.
- Sign-in, account checks, and messages you send use OpenAI services. Bypass Software has no separate account service or upload server for your credentials, recordings, or drafts. Sharing a screen makes the live view available to viewers with the local link while sharing is active.

## Build

Run `.\build.ps1` in PowerShell to build the app from source. GitHub Releases includes the OpenAI-signed runtime and its [license](https://github.com/ArthOfficial/Bypass-Software/releases/latest/download/Codex-LICENSE.txt) and [notices](https://github.com/ArthOfficial/Bypass-Software/releases/latest/download/Codex-NOTICE.txt). Each user signs in separately. Account files, logs, and recordings stay in the folder or Windows profile selected during setup.
