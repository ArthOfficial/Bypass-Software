# Niilit

Niilit is a Windows desktop app for screen sharing, recording with playback, and notification testing. It also has a ChatGPT notification with a message composer, screenshot attachments, image previews, and saved system instructions.

## Build and run

On Windows with .NET Framework 4.8, run `.\build.ps1` in PowerShell to build `niilit.exe`. Launch the executable from the project folder.

The current version is **1.25.0**. Open **Chat alert** from Niilit or press **Ctrl+Shift+O**. In **Notifications**, use the Chat shortcut menu to select **Chat F9**, return to **Chat Ctrl+Shift+O**, or turn the shortcut off. The setting applies until Niilit exits. The shortcut shows or hides the alert even while another app has focus. The alert stays pinned above other desktop windows while it is open.

If the message box loses focus, click **Message · Click to type**. Select a display and click **Capture** for each screenshot you want to attach, or paste an image with **Ctrl+V**. With an image-capable model selected, **Send** submits all draft images together, even with a blank message box. Each sent message keeps clickable thumbnails for its images in the conversation. Later requests exclude the sent images. Use the gear beside **Send** to edit system instructions.

Niilit ignores alert shortcut presses that arrive within 200 ms of an accepted press. This applies to both the Chat alert and the regular alert.

The Chat alert shows **5hr limit: xx%** when the active Codex account reports a five-hour allowance. **Reset (X)** shows the number of banked resets next to the limit and appears only when the account has one or more. Confirming the action asks Codex to apply one to eligible usage limits.

You can run the executable from a USB drive on a compatible Windows PC. Saved sign-ins stay in the Windows user profile for the PC where you signed in. Use the Chat alert’s account dropdown to switch saved accounts between replies. Open **Manage accounts…** to add a profile or sign in. Codex sign-in uses that PC’s Codex runtime.

GitHub pull requests record changes to the app. Recordings, logs, and local builds are stored on the machine that creates them.
