const hostName = "com.trackharbor.capture";
const menuId = "trackharbor-send-link";
let pending = Promise.resolve();

chrome.runtime.onInstalled.addListener(() => {
  chrome.contextMenus.create({
    id: menuId,
    title: "Send link to TrackHarbor",
    contexts: ["link"],
    targetUrlPatterns: ["http://*/*", "https://*/*"]
  }, () => {
    if (chrome.runtime.lastError) console.warn("TrackHarbor link menu could not be created.");
  });
});

chrome.action.onClicked.addListener(tab => enqueue(tab.id, tab.url, tab.title));
chrome.contextMenus.onClicked.addListener((info, tab) => {
  if (info.menuItemId === menuId) enqueue(tab?.id, info.linkUrl);
});

function enqueue(tabId, url, title) {
  const request = { version: 1, requestId: crypto.randomUUID(), url, title: title?.slice(0, 512) };
  pending = pending.then(() => send(tabId, request)).catch(() => {});
}

async function send(tabId, request) {
  let status = "invalid";
  if (/^https?:\/\//i.test(request.url ?? "") && request.url.length <= 8192) {
    await feedback(tabId, "…", "Saving to TrackHarbor", "#375266");
    try {
      const response = await chrome.runtime.sendNativeMessage(hostName, request);
      status = response?.status;
    } catch {
      status = "disconnected";
    }
  }
  switch (status) {
    case "added": return feedback(tabId, "✓", "Added ✓ · TrackHarbor", "#146C43");
    case "duplicate": return feedback(tabId, "=", "Already in inbox · TrackHarbor", "#375266");
    case "invalid": return feedback(tabId, "!", "TrackHarbor accepts HTTP and HTTPS links", "#A12834");
    case "unavailable": return feedback(tabId, "!", "Could not save to the TrackHarbor inbox. Try again.", "#A12834");
    default: return feedback(tabId, "!", "TrackHarbor connection unavailable. Open the app’s Chrome integration settings.", "#A12834");
  }
}

async function feedback(tabId, text, title, color) {
  const tab = Number.isInteger(tabId) && tabId >= 0 ? { tabId } : {};
  // A closed tab must not prevent a requested link from being saved.
  await Promise.allSettled([
    chrome.action.setBadgeText({ ...tab, text }),
    chrome.action.setBadgeBackgroundColor({ ...tab, color }),
    chrome.action.setTitle({ ...tab, title })
  ]);
}
