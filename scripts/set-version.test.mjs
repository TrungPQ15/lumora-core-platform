import assert from "node:assert/strict";
import { spawnSync } from "node:child_process";
import { mkdtemp, readFile, rm, writeFile } from "node:fs/promises";
import { tmpdir } from "node:os";
import { join } from "node:path";
import { fileURLToPath } from "node:url";
import test from "node:test";

const scriptPath = fileURLToPath(new URL("./set-version.mjs", import.meta.url));

test("updates the shared project version", async (t) => {
  const directory = await mkdtemp(join(tmpdir(), "lumora-version-"));
  t.after(() => rm(directory, { recursive: true, force: true }));

  const propsPath = join(directory, "Directory.Build.props");
  await writeFile(
    propsPath,
    "<Project><PropertyGroup><Version>0.1.0</Version></PropertyGroup></Project>",
  );

  const result = spawnSync(
    process.execPath,
    [scriptPath, "0.2.0", propsPath],
    { encoding: "utf8" },
  );

  assert.equal(result.status, 0, result.stderr);
  assert.match(await readFile(propsPath, "utf8"), /<Version>0\.2\.0<\/Version>/);
});

test("rejects invalid versions without changing the project file", async (t) => {
  const directory = await mkdtemp(join(tmpdir(), "lumora-version-"));
  t.after(() => rm(directory, { recursive: true, force: true }));

  const initialContents =
    "<Project><PropertyGroup><Version>0.1.0</Version></PropertyGroup></Project>";
  const propsPath = join(directory, "Directory.Build.props");
  await writeFile(propsPath, initialContents);

  const result = spawnSync(
    process.execPath,
    [scriptPath, "not-a-version", propsPath],
    { encoding: "utf8" },
  );

  assert.notEqual(result.status, 0);
  assert.match(result.stderr, /stable semantic version/);
  assert.equal(await readFile(propsPath, "utf8"), initialContents);
});
