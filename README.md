# Bypass Software

Bypass Software is a Windows desktop app for screen sharing, recording with playback, and notification testing. It also has a ChatGPT notification with a message composer, screenshot attachments, image previews, and saved system instructions.

## Download and run

Download `Bypass-Software.exe` from [GitHub Releases](https://github.com/ArthOfficial/bypass/releases). Run it directly from a writable folder or USB drive on Windows with .NET Framework 4.8. Bypass Software runs as the signed-in Windows user with `asInvoker` and `uiAccess="false"`.

To build from source, run `.\build.ps1` in PowerShell.

Enable **Keep running in tray when closed** to keep shortcuts and active alerts working after closing the dashboard. Use **Exit Bypass Software** from the tray menu to quit.

## Chat alert

Press **F9** to show or hide the alert. You can also open it with **Chat alert** in the dashboard. In **Notifications**, use the Chat shortcut menu to choose **Chat Ctrl+Shift+O**, return to **Chat F9**, or turn the shortcut off for the session. The alert stays pinned above regular desktop windows while it is open.

If the message box loses focus, click **Message · Click to type**. Select a display and click **Capture** for each screenshot you want to attach, or paste an image with **Ctrl+V**. With an image-capable model selected, **Send** submits all draft images together, even with a blank message box. Each sent message keeps clickable thumbnails for its images in the conversation. Later requests exclude the sent images. Use the gear beside **Send** to edit system instructions.

Bypass Software ignores alert shortcut presses that arrive within 200 ms of an accepted press. This applies to both the Chat alert and the regular alert.

The Chat alert shows **5hr limit: xx%** and **Reset (X)** for the active Codex account. **Reset (0)** stays visible and disabled when no banked resets are available. A dash indicates a value is unavailable or still loading. Confirming a reset asks Codex to apply one to eligible usage limits.

## Codex accounts

Install the [Codex runtime](https://developers.openai.com/codex/cli) on the PC and sign in with your own ChatGPT account. Codex is available on ChatGPT Free, with usage subject to the account’s plan limits. [Using Codex with your ChatGPT plan](https://help.openai.com/en/articles/11369540-using-codex-with-your-chatgpt-plan)

Saved sign-ins stay in the Windows user profile for the PC where you signed in. Sign in again on a new PC. Use the alert’s account dropdown to switch between saved accounts or choose **Manage accounts…** to add one.

The release contains the executable. Keep your logs, recordings, and account files private.
