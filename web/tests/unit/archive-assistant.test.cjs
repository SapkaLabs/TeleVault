const assert = require("node:assert/strict");
const path = require("node:path");
const { test } = require("node:test");
const { build } = require("esbuild");
const { JSDOM } = require("jsdom");
const { act, createElement } = require("react");

const configuration = build({
  stdin: {
    contents: 'export { ArchiveConnectionSettings } from "./archive-connection-settings";',
    resolveDir: path.join(__dirname, "../.."),
  },
  bundle: true, format: "cjs", platform: "node", external: ["react", "react/jsx-runtime"], write: false,
}).then(result => {
  const module = { exports: {} };
  new Function("require", "module", result.outputFiles[0].text)(require, module);
  return module.exports.ArchiveConnectionSettings;
});

test("MCP settings expose the HTTP endpoint and edit overlapping sources independently", async t => {
  const Settings = await configuration;
  const { window } = new JSDOM('<div id="fixture"></div>');
  const { document } = window;
  const globals = { window, document, IS_REACT_ACT_ENVIRONMENT: true };
  Object.assign(globalThis, globals);
  const root = require("react-dom/client").createRoot(document.querySelector("#fixture"));
  t.after(async () => {
    await act(async () => root.unmount());
    window.close();
    for (const key of Object.keys(globals)) delete globalThis[key];
  });

  const base = "/api/v1/access/archive-connections";
  const token = "c".repeat(64);
  const grant = "b".repeat(64);
  const defaultId = "d4065ad0-6d0a-4c78-92a9-0fd49b548291";
  const endpoint = "http://synthetic-archive.localhost:41234/mcp";
  const projects = { id: "41000000-aaaa-4aaa-aaaa-aaaaaaaaaaaa", name: "Projects", revision: 0, chats: [{ account: 1, chat: 2 }] };
  const community = { id: "42000000-bbbb-4bbb-bbbb-bbbbbbbbbbbb", name: "Community", revision: 0, chats: projects.chats };
  const createRequests = [];
  const updates = [];
  const tokenRequests = [];
  const defaults = [];
  t.mock.method(globalThis, "fetch", async (url, options) => {
    assert.equal(options.headers.Authorization, "Bearer " + grant);
    assert.equal(options.cache, "no-store");
    if (url === "/api/v1/reader/accounts") return Response.json([{ id: 1, name: "Synthetic archive" }]);
    if (url.startsWith("/api/v1/reader/accounts/1/chats?")) return Response.json({ next: null, chats: [{
      account: 1, account_name: "Synthetic archive", chat: 2, name: "Workshop", selected: true,
      desired_revision: 0, applied_revision: 0, peer_kind: "group", preview: "", source_time: null,
    }] });
    if (url === "/api/v1/access/archive-topics") return Response.json([]);
    if (url === base) return Response.json({
      has_token: false, default_enabled: false, default_source_id: defaultId, sources: [], endpoint,
    });
    if (url === base + "/token") {
      tokenRequests.push(options.method);
      if (options.method === "DELETE") return new Response(null, { status: 204 });
      return Response.json({ token });
    }
    if (url === base + "/default") {
      const data = JSON.parse(options.body);
      defaults.push(data.enabled);
      return Response.json(data);
    }
    if (url === base + "/sources") {
      const data = JSON.parse(options.body);
      createRequests.push(data);
      return Response.json(data.name === projects.name ? projects : community, { status: 201 });
    }
    if (url === base + "/sources/" + projects.id) {
      const data = JSON.parse(options.body);
      updates.push(data);
      return Response.json({ id: projects.id, name: data.name, revision: 1, chats: data.chats });
    }
    assert.fail("Unexpected settings request " + url);
  });

  const button = name => Array.from(document.querySelectorAll("button")).find(node => node.textContent.trim() === name);
  const input = name => Array.from(document.querySelectorAll("label")).find(node => node.textContent.trim() === name)?.querySelector("input");
  const click = async control => {
    assert.ok(control);
    await act(async () => control.click());
  };
  const changeName = value => act(async () => {
    const field = input("Data source name");
    Object.getOwnPropertyDescriptor(window.HTMLInputElement.prototype, "value").set.call(field, value);
    field.dispatchEvent(new window.Event("input", { bubbles: true }));
  });

  await act(async () => root.render(createElement(Settings, { grant, lock: () => assert.fail("Viewer unexpectedly locked") })));
  assert.equal(document.querySelector("h2").textContent, "MCP");
  assert.equal(input("MCP endpoint").value, endpoint);
  assert.equal(input("Archive ID"), undefined);
  assert.deepEqual(JSON.parse(document.querySelector("textarea").value), {
    mcpServers: {
      "televault-archive": { type: "http", url: endpoint, headers: { Authorization: "Bearer <your API token>" } },
    },
  });
  assert.equal(input("Enable Default").checked, false);
  assert.equal(input("API token"), undefined);
  await click(button("Issue API token"));
  assert.equal(input("API token").value, token);
  assert.equal(input("API token").closest("fieldset").querySelector("legend").textContent, "API tokens");
  assert.ok(!document.querySelector("textarea").value.includes(token));
  await click(button("Done"));
  assert.equal(input("API token"), undefined);
  await click(input("Enable Default"));
  assert.deepEqual(defaults, [true]);

  for (const source of [projects, community]) {
    await click(button("Add data source"));
    await changeName(source.name);
    await click(input("Workshop"));
    await click(button("Create data source"));
    assert.ok(button(source.name));
  }
  assert.deepEqual(createRequests, [
    { name: "Projects", chats: projects.chats },
    { name: "Community", chats: community.chats },
  ]);
  await click(button("Projects"));
  assert.equal(input("Workshop").checked, true);
  await click(input("Workshop"));
  await changeName("Project Notes");
  await click(button("Save data source"));
  assert.deepEqual(updates, [{ revision: 0, name: "Project Notes", chats: [] }]);
  assert.ok(button("Project Notes"));
  await click(button("Community"));
  assert.equal(input("Workshop").checked, true);

  await click(button("Revoke API token"));
  await click(button("Revoke token"));
  assert.deepEqual(tokenRequests, ["POST", "DELETE"]);
  assert.ok(button("Issue API token"));
  assert.ok(button("Community"));
});
