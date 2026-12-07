import { readFile, writeFile } from "node:fs/promises";
import { resolve } from "node:path";
import { fileURLToPath } from "node:url";

const [version, propsPathArgument] = process.argv.slice(2);

if (!/^(0|[1-9]\d*)\.(0|[1-9]\d*)\.(0|[1-9]\d*)$/.test(version ?? "")) {
  throw new Error("A stable semantic version in X.Y.Z format is required.");
}

const propsPath = propsPathArgument
  ? resolve(propsPathArgument)
  : fileURLToPath(new URL("../Directory.Build.props", import.meta.url));
const contents = await readFile(propsPath, "utf8");
const versionElement = /<Version>[^<]*<\/Version>/;

if (!versionElement.test(contents)) {
  throw new Error(`Could not find a <Version> property in ${propsPath}.`);
}

const updatedContents = contents.replace(
  versionElement,
  `<Version>${version}</Version>`,
);

if (updatedContents !== contents) {
  await writeFile(propsPath, updatedContents);
}
