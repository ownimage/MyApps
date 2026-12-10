# MyHID PCServer

PCServer combines the Windows mouse and MIDI capture, input replay, and MyHID Phone Buttons server in one desktop app. It uses WPF and .NET 8, ASP.NET Core for the listeners, Win32 Raw Input and mouse hooks, Windows Multimedia MIDI, and SendInput. The optional Cloudflare tunnel uses the existing `cloudflared` installation.

## Build and run

From the repository root, build with the .NET SDK:

```powershell
powershell -ExecutionPolicy Bypass -File MyHID\PCServer\build.ps1
.\StartMyHIDServer.cmd
```

The script builds one lightweight package in `out`, including PhoneButtons. Close any copy running from that folder before rebuilding. To install on a second Windows PC, copy the whole `out` folder and run `PCServer.exe` with the x64 .NET 8 Windows Desktop Runtime and ASP.NET Core Runtime installed. If both frameworks come from a per-user SDK, use its `dotnet.exe` to run `PCServer.dll` directly. The desktop app follows Windows app light/dark mode, accent colour and contrast themes.

The repository build reads and writes `MyHID/PCServer/config.json`. A standalone copy uses `config.json` alongside the executable. This file contains MIDI mappings, HID axis mappings, PhoneButtons layouts and application assignments. PhoneButtons saves to the same file as the desktop app. The first launch imports settings from the previous PCServer version when available, or uses the bundled defaults from the legacy server. Pairing credentials are stored separately in the Windows user's app data.

Close the legacy server and capture programs before starting PCServer. PCServer listens on TCP 5000 for the phone and TLS-protected TCP 7801 for the PC peer. Allow PCServer through Windows Firewall on the private network if the other device cannot connect. The app runs in the signed-in Windows desktop session. Windows blocks replay into targets running at a higher integrity level.

### Smart App Control

- **For your own development PC:** open **Windows Security → App & browser control → Smart App Control settings → Off**, then retry PCServer. This disables Smart App Control system-wide; read any warning about re-enabling it before proceeding.

## One PC

1. On **Mouse**, select **This PC** and the mouse mode, then apply the settings.
2. **Gated** uses Back/Forward by default. Hold Back for rotation or Forward for translation. The receiver uses the active application's six-axis layout.
3. On **MIDI**, select the input device and **This PC**, then apply the settings. **Simulate MIDI** sends note 60 on channel 1.

Select a device or **All mice** in the **Mouse device** dropdown. To find a device, stop capture, click **Identify mouse**, and move that mouse. **Learn rotate button** and **Learn translate button** listen for the middle, Back or Forward button while capture is stopped. Click **Apply mouse settings** to use the selections.

**Monitor** displays hardware paths, deltas, wheel and button data. **Mirror** sends relative movement, up to five buttons, and both wheels to the paired PC while leaving the source mouse active. In **Gated**, **All mice** uses the Windows hook to suppress normal pointer and wheel events while a mode button is held. Choosing one mouse filters the mappings to that mouse and leaves normal Windows pointer and button events active. MIDI supports channel messages and system short-message monitoring. SysEx buffers and MIDI output are outside the capture path.

### Learn a MIDI mapping

1. On the **MIDI** tab of the receiving PC, choose **All applications** for defaults, or select a running application (shown with its icon). App-specific mappings override the same MIDI control; other controls keep their defaults. Saved applications stay in the list when closed. Choose **Add MIDI mapping**.
2. Play a MIDI note, move a controller, or press a program button. PCServer accepts the input from the selected local device or a connected PC that is forwarding MIDI.
3. Press the keyboard key or chord to save it immediately. For keys such as F13–F24 or media keys, choose from the **Key** dropdown and select **Save mapping**.
4. To refine a mapping, select it and change its key action or modifiers. **Press** taps the chord. **Key down** holds it until a matching **Key up** mapping from the same MIDI source, or until capture stops or the connection ends. **Follow MIDI note** holds the chord for the length of the note. **Toggle** holds the chord on the first MIDI press and releases it on the next; note release does not change it.
5. For multiple keystrokes from one MIDI control, choose **Sequence**. Enter one key/chord per line (for example `Alt+D`, then `F14`), or choose/record keys and use **Append selected key to sequence**. Set the delay between steps (default **100 ms**, range 0-10000 ms), then save. Each step is pressed and released before the next. Repeated triggers queue their sequences in order.

Open the **Application** dropdown and type part of an application or executable name in **Find application**. Matching ignores case; **Clear** restores the list, and Enter chooses the first match. Background processes are hidden by default; check **ALL** beside **Refresh apps** to include them. This preference is saved. Applications with visible windows and previously saved mappings remain available, including saved apps that are closed.

The mapping list fills the available window height and scrolls independently. Selecting an application edits its mappings; replay always follows the foreground application on the receiving PC. Remove an app override to restore that control's default. Changing foreground application, stopping/resetting MIDI, disconnecting the source, or pausing replay releases held keys and cancels unfinished sequences.

## Two PCs

1. On the receiving PC, open **Pairing** and choose **Create and copy invitation**.
2. On the capturing PC, paste the invitation into **PC invitation** and choose **Pair with remote PC**. The invitation includes the receiver's LAN address, TLS certificate fingerprint and a one-time secret. It expires after five minutes.
3. On the capturing PC, select **Paired PC** on the **Mouse** or **MIDI** tab and apply that tab's settings. The connection can send input in either direction.

PCServer keeps one PC peer and one phone pairing concurrently. The capturing PC reconnects automatically. A lost connection releases held remote inputs. Remote Gated capture disarms on disconnect. Apply capture settings again after reconnecting to resume Gated mode. Use **Test peer** for a connection check. **Ctrl+Alt+Shift+Q** stops capture and pauses replay.

## Phone Buttons

On the receiving PC, open **PhoneButtons** and choose **Show pairing QR**. Scan it with the phone camera, open the invitation in the browser you want to use, and tap **Pair phone**. This opens the live PCServer page in that browser. The browser gets its own pairing, independent of the PC connection.

To stay inside the full-screen PhoneButtons app hosted by MyApps, start the Cloudflare tunnel in PCServer (or enter your existing HTTPS tunnel), then choose **Show pairing QR**. In the hosted PhoneButtons app use **Settings → Server → Scan QR**. It pairs and connects from the MyApps screen. PCServer accepts this hosted flow from `https://ownimage.github.io`.

The LAN URL works on a trusted same-network connection. For HTTPS, choose **Start Cloudflare tunnel** before showing the QR, or enter your existing named tunnel's HTTPS origin. The named tunnel must point to `http://127.0.0.1:5000`. Set `MYHID_CLOUDFLARED` to the executable path if needed. A new quick tunnel has a new browser origin, so remove the previous phone pairing before issuing a new QR for that address. The PC link stays on the LAN.

The phone app supports button presses, press-and-hold, foreground layouts and the existing application and layout editors. On the PCServer machine, **PhoneButtons → Edit application layouts** opens the web editor in the desktop browser independently of phone pairing. PCServer serves PhoneButtons and its shared assets.

## Verify

```powershell
dotnet run --project MyHID/PCServer/tests/PCServer.Tests.csproj -c Release
dotnet run --project MyHID/PCServer/tests/PCServer.Tests.csproj -c Release -- --tcp
```

The default checks load the desktop tabs and theme resources, then exercise HTTP, WebSockets, TLS, input routing and configuration using in-memory Kestrel connections and a recording replay sink. The TCP variant requires the usual listener ports to be free. Use the two-PC and phone steps above to check your physical devices and your tunnel.
