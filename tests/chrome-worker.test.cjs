const assert = require("node:assert/strict");
const { randomUUID } = require("node:crypto");
const fs = require("node:fs");
const path = require("node:path");
const test = require("node:test");
const vm = require("node:vm");

test("toolbar and context menu send the correct URLs in click order and report the result", async () => {
  const events = {};
  const requests = [];
  const badges = [];
  const titles = [];
  const listen = name => ({ addListener: handler => { events[name] = handler; } });
  const chrome = {
    runtime: {
      onInstalled: listen("install"),
      async sendNativeMessage(host, request) {
        assert.equal(host, "com.trackharbor.capture");
        requests.push(request);
        if (request.url.endsWith("/offline")) throw new Error("no host");
        return { status: requests.length === 1 ? "added" : "duplicate" };
      }
    },
    contextMenus: {
      onClicked: listen("link"),
      create(options, callback) { events.menu = options; callback(); }
    },
    action: {
      onClicked: listen("page"),
      setBadgeText: ({ text }) => badges.push(text),
      setBadgeBackgroundColor() {},
      setTitle: ({ title }) => titles.push(title)
    }
  };
  const context = vm.createContext({ chrome, crypto: { randomUUID }, console });
  vm.runInContext(fs.readFileSync(path.join(__dirname, "../extension/chrome/worker.js"), "utf8"), context);
  events.install();
  const page = "https://www.youtube.com/watch?v=123&list=456&index=3";
  const link = "https://soundcloud.com/artist/track";
  events.page({ id: 1, url: page, title: "Video" });
  events.link({ menuItemId: events.menu.id, pageUrl: page, linkUrl: link }, { id: 1 });
  events.page({ id: 1, url: "https://example.com/offline" });
  events.page({ id: 1, url: "chrome://extensions" });
  await vm.runInContext("pending", context);

  assert.deepEqual(requests.map(request => request.url), [page, link, "https://example.com/offline"]);
  assert.equal(requests[0].title, "Video");
  assert.equal(new Set(requests.map(request => request.requestId)).size, 3);
  assert.deepEqual(badges, ["…", "✓", "…", "=", "…", "!", "!"]);
  assert.match(titles.at(-2), /connection unavailable/i);
});
