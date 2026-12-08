// MyHID — Settings page (Display / Server tabs) built on the shared
// smd-page + smd-tabs + smdSettingsPage framework. The Server tab holds the
// server ADDRESS (https / address / port + Scan QR) plus the connection tools and
// log — the app may be served by that server (same origin) or from elsewhere and
// pointed at it here.

function getSettingsSections() {
  return smdGetSettingsSections();
}

function buildSettingsContent() {
  smdBuildSettingsPage();
}

// "Show background apps" is a global setting (Server tab); the Manage App page
// reads it when building its app dropdown.
function getShowBackgroundApps() {
  return localStorage.getItem(smdKey("showBackgroundApps")) === "true";
}

function setShowBackgroundApps(enabled) {
  localStorage.setItem(smdKey("showBackgroundApps"), enabled ? "true" : "false");
}

function changeShowBackgroundApps(enabled) {
  setShowBackgroundApps(enabled);
}

// Danger tab: the "Show danger" switch reveals the danger rows.
function changeShowDanger(enabled) {
  smdChangeShowDanger(enabled, ["noCacheRow", "refreshAppRow", "clearStorageRow"]);
}

// Danger tab: clear ONLY this app's own data (its storage prefix) - it no longer
// wipes every other app's keys, and the shared image library is never touched.
// The page reloads afterwards so the socket/connection state resets.
function clearLocalStorage() {
  smdConfirmClearAllData({
    content: "Clear ALL MyHID data? This cannot be undone.",
    onClear: function () { window.location.reload(); }
  });
}

// ---- Server address (Settings -> Server) ------------------------------------
// The app may be served BY the Flask server (same origin) or elsewhere (GitHub
// Pages, or a Cloudflare-tunnelled https server) and pointed at it here. See
// myhidServerBase() in api.js for how these fields become a request URL.

// Mirror the fields into storage. An ACTIVE socket was built for the OLD address,
// so drop it — the next Connect builds one for the new address.
function serverAddressChanged() {
  localStorage.removeItem(smdKey("pcserverPairing"));
  var addr = document.getElementById("serverAddressInput");
  var port = document.getElementById("serverPortInput");
  var https = document.getElementById("serverHttps");
  if (addr) localStorage.setItem(smdKey("serverAddress"), (addr.value || "").trim());
  if (port) localStorage.setItem(smdKey("serverPort"), (port.value || "").trim());
  if (https) localStorage.setItem(smdKey("serverHttps"), https.checked ? "true" : "false");
  if (myhidSocket.isActive()) myhidSocket.disconnect();
}

function restoreServerAddress() {
  var addr = document.getElementById("serverAddressInput");
  var port = document.getElementById("serverPortInput");
  var https = document.getElementById("serverHttps");
  var hostedPairing = myhidHostedPairing();
  if (window.myhidPCServer) {
    if (addr) { addr.value = location.hostname; addr.readOnly = true; }
    if (port) { port.value = location.port; port.readOnly = true; }
    if (https) {
      https.checked = location.protocol === "https:";
      https.setAttribute("disabled", "");
    }
    var scan = document.getElementById("btnScanServerQr");
    if (scan) scan.hidden = true;
    return;
  }
  if (hostedPairing) {
    var pairedServer = new URL(hostedPairing.origin);
    if (addr) addr.value = pairedServer.hostname;
    if (port) port.value = pairedServer.port;
    if (https) https.checked = true;
    return;
  }
  if (addr) addr.value = myhidServerAddress();
  if (port) port.value = myhidServerPort();
  if (https) https.checked = myhidServerHttps();
}

// ---- Scan the server QR (shared <smd-qr-import> in raw mode) ----------------

var _serverScanCloseTimer = null;

function myhidPCServerInvitation(text) {
  try {
    var url = new URL(String(text || "").trim());
    if ((url.protocol === "http:" || url.protocol === "https:") &&
        !url.username && !url.password && url.pathname === "/pair" && !url.search &&
        /^#[a-f0-9]{64}$/i.test(url.hash)) {
      return url.href;
    }
  } catch (e) { /* Legacy server addresses may omit the scheme. */ }
  return null;
}

function openServerScan() {
  var page = document.getElementById("serverScanPage");
  if (!page) return;
  clearTimeout(_serverScanCloseTimer);
  page.classList.remove("d-none");
  page.title = "Scan server QR";
  page.content = '<smd-qr-import id="serverQrImport" raw autostart></smd-qr-import>';
  page.buttons = [{ text: "Cancel", variant: "secondary", action: "cancel", id: "btnServerScanCancel" }];
  if (!page.__serverScanBound) {
    page.__serverScanBound = true;
    page.addEventListener("smd-page-action", function () { hideServerScan(); });
    page.addEventListener("smd-qr-import-complete", function (e) {
      var text = e.detail && e.detail.data;
      var invitation = myhidPCServerInvitation(text);
      if (invitation) {
        hideServerScan();
        _commLine("Pairing with PCServer…", "info");
        myhidPairHostedPhone(invitation).then(function () {
          myhidSocket.disconnect();
          restoreServerAddress();
          _commLine("PCServer paired. Connecting…", "ok");
          connectServer();
        }).catch(function (error) {
          _commLine(error.message || "Could not pair with PCServer.", "error");
        });
        return;
      }
      var addr = myhidParseServerUrl(text);
      if (!addr) { _commLine("That QR is not a server address", "error"); hideServerScan(); return; }
      var addrEl = document.getElementById("serverAddressInput");
      if (addrEl) addrEl.value = addr.address;
      var portEl = document.getElementById("serverPortInput");
      if (portEl) portEl.value = addr.port;
      var httpsEl = document.getElementById("serverHttps");
      if (httpsEl) httpsEl.checked = addr.https;
      serverAddressChanged();
      _commLine("server address set from QR: " + (addr.https ? "https" : "http") + "://" + addr.address + (addr.port ? ":" + addr.port : ""), "ok");
      hideServerScan();
    });
  }
  page.show();
}

function hideServerScan() {
  var page = document.getElementById("serverScanPage");
  if (!page) return;
  // The page is hidden (d-none), not removed, so stop the camera explicitly.
  var imp = page.querySelector("smd-qr-import");
  if (imp && imp.stop) imp.stop();
  page.hide();
  clearTimeout(_serverScanCloseTimer);
  _serverScanCloseTimer = setTimeout(function () { page.classList.add("d-none"); }, Math.max(0, (page.slideDuration || 0) + 50));
}

// Runs after the Settings page is (re)built: restore the server address fields,
// refresh the Server tab's button states + log from live state, restore the
// background-apps switch, and point the share QR at this server.
function restoreServerTab() {
  restoreServerAddress();
  var state = myhidSocket.getStatus();
  _renderConnStatus(state.status, state.detail);
  _renderCommLog();
  var cb = document.getElementById("showBackgroundApps");
  if (cb) cb.checked = getShowBackgroundApps();
  var qr = document.getElementById("shareQrCode");
  // Share the URL this app was actually loaded from (including a repo prefix
  // such as /MyApps/), not origin + a hard-coded path.
  var here = window.location.href.split(/[?#]/)[0];
  if (qr) qr.setAttribute("value", here.replace(/index\.html$/, ""));
}

function openSettings() {
  smdSetupSettingsPage({ restore: restoreServerTab, dangerIds: ["noCacheRow", "refreshAppRow", "clearStorageRow"] });
}

function closeSettings() {
  smdHideSettingsPage();
}
