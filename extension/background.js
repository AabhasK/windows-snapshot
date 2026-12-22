const HOST = 'com.windowsnapshot.tabs';

let port = null;
let timer = null;

async function send() {
  const windows = await chrome.windows.getAll({ populate: true, windowTypes: ['normal'] });
  const list = windows
    .filter((w) => !w.incognito)
    .map((w) => {
      const active = w.tabs.find((t) => t.active);
      return {
        ActiveTitle: active ? active.title : '',
        Tabs: w.tabs.map((t) => t.pendingUrl || t.url).filter((url) => /^(https?|file):/.test(url)),
      };
    });

  if (!port) {
    port = chrome.runtime.connectNative(HOST);
    port.onDisconnect.addListener(() => {
      console.log('Disconnected:', chrome.runtime.lastError && chrome.runtime.lastError.message);
      port = null;
      setTimeout(schedule, 10000);
    });
  }
  port.postMessage({ Windows: list });
}

// One page load fires many events, so wait for them to calm down.
function schedule() {
  clearTimeout(timer);
  timer = setTimeout(send, 400);
}

chrome.tabs.onCreated.addListener(schedule);
chrome.tabs.onRemoved.addListener(schedule);
chrome.tabs.onMoved.addListener(schedule);
chrome.tabs.onAttached.addListener(schedule);
chrome.tabs.onActivated.addListener(schedule);
chrome.tabs.onUpdated.addListener((id, change) => {
  if (change.url || change.title) schedule();
});
chrome.runtime.onStartup.addListener(schedule);
chrome.runtime.onInstalled.addListener(schedule);
