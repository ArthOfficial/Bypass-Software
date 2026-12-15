# Bypass Software

Bypass Software is a portable Windows app for screen sharing, local recording and playback, and notification testing. Its chat alert supports text, screenshot attachments, image previews, and switching between your own AI accounts.

## Download

Download `Bypass-Software.exe` from [GitHub Releases](https://github.com/ArthOfficial/Bypass-Software/releases). Run it on Windows with .NET Framework 4.8. The app runs with your Windows user permissions.

## Run from a USB drive

1. Copy the executable into a private folder on your USB drive. Run it and approve **Portable storage** to keep the app's data in that folder. If Windows treats the drive as fixed storage, run `.\Bypass-Software.exe --portable` from PowerShell to open the same prompt.
2. To use chat, install the official [Codex CLI](https://developers.openai.com/codex/cli) on each PC and sign in through the app with your own ChatGPT account. Plan and usage limits apply. You can use the screen and notification tools without an AI account.
3. Close the app before ejecting the drive. Use the **same folder** on the next trusted PC to reuse your saved preferences and eligible sign-ins. OpenAI may ask you to sign in again if a session expires or is revoked.

Portable sign-ins live in the folder's `data` directory. They are separate from the executable. This mode does not encrypt the saved credentials at the file level. Use an encrypted USB drive and keep the folder private. Choose **No** at the portable storage prompt to keep sign-ins in your Windows profile instead.

## Capture, sharing, and chat

- **Share screen** starts a local viewer for the selected display. Only share the viewer link with your intended viewers on a trusted network. **Record** saves locally and **Play** opens the recording.
- **F9** toggles the chat alert. Use the floating eye or the tray menu if the shortcut is already reserved. The alert uses Windows' normal desktop window controls.
- A captured or pasted image stays in the draft until you press **Send**. You can attach several images and open thumbnails in the chat history. The gear opens your chat instructions.
- Sign-in, account checks, and messages you send use OpenAI services. Bypass Software has no separate account service or upload server for your credentials, recordings, or drafts. Sharing a screen makes the live view available to viewers with the local link while sharing is active.

## Build

Run `.\build.ps1` in PowerShell to build the executable from source. The release contains the application only. Your local account data, logs, and recordings are excluded.
