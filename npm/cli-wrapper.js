#!/usr/bin/env node

const { execFileSync, spawnSync } = require("child_process");
const path = require("path");
const fs = require("fs");

const PLATFORM_MAPPING = {
  "win32-x64": { pkg: "@fluxzy/cli-win32-x64", bin: "fluxzy.exe" },
  "win32-ia32": { pkg: "@fluxzy/cli-win32-ia32", bin: "fluxzy.exe" },
  "win32-arm64": { pkg: "@fluxzy/cli-win32-arm64", bin: "fluxzy.exe" },
  "linux-x64": { pkg: "@fluxzy/cli-linux-x64", bin: "fluxzy" },
  "linux-arm64": { pkg: "@fluxzy/cli-linux-arm64", bin: "fluxzy" },
  "darwin-x64": { pkg: "@fluxzy/cli-darwin-x64", bin: "fluxzy" },
  "darwin-arm64": { pkg: "@fluxzy/cli-darwin-arm64", bin: "fluxzy" },
};

const key = `${process.platform}-${process.arch}`;
const mapping = PLATFORM_MAPPING[key];

if (!mapping) {
  console.error(
    `Error: Unsupported platform ${process.platform}-${process.arch}`
  );
  console.error(`Supported platforms: ${Object.keys(PLATFORM_MAPPING).join(", ")}`);
  process.exit(1);
}

let binPath;
try {
  const pkgDir = path.dirname(require.resolve(`${mapping.pkg}/package.json`));
  binPath = path.join(pkgDir, "bin", mapping.bin);
} catch {
  console.error(
    `Error: Platform package '${mapping.pkg}' is not installed.`
  );
  console.error(
    `This usually means your platform (${key}) was not included during installation.`
  );
  console.error(`Try reinstalling: npm install -g @fluxzy/cli`);
  process.exit(1);
}

if (!fs.existsSync(binPath)) {
  console.error(`Error: Binary not found at ${binPath}`);
  process.exit(1);
}

const args = process.argv.slice(2);

// Tells the binary that npm owns its files, see `fluxzy update`
const env = { ...process.env, FLUXZY_INSTALL_CHANNEL: "npm" };

const PACKAGE = "@fluxzy/cli";

function isGlobalInstall(npmOptions) {
  const root = spawnSync("npm", ["root", "-g"], { ...npmOptions, encoding: "utf8" });

  if (root.status !== 0 || !root.stdout) {
    return false;
  }

  try {
    const globalRoot = fs.realpathSync(root.stdout.trim()) + path.sep;
    return fs.realpathSync(__dirname).startsWith(globalRoot);
  } catch {
    return false;
  }
}

// `fluxzy update` is carried out here and not by the binary: npm replaces the binary,
// which Windows refuses for as long as it runs.
function update() {
  const json = args.includes("--json") || args.includes("-j");

  const check = spawnSync(binPath, ["update", "--check", "--json"], {
    env,
    stdio: ["ignore", "pipe", json ? "inherit" : "ignore"],
    encoding: "utf8",
  });

  let status = null;

  if (check.status === 0) {
    try {
      status = JSON.parse(check.stdout);
    } catch {
      status = null;
    }
  }

  if (!status) {
    if (!json) {
      // Run again to show the failure as text
      spawnSync(binPath, ["update", "--check"], { env, stdio: "inherit" });
    }
    process.exit(check.status || 1);
  }

  if (!status.updateAvailable) {
    console.log(
      json
        ? JSON.stringify(status, null, 2)
        : `fluxzy ${status.currentVersion} is up to date (npm)`
    );
    process.exit(0);
  }

  // npm is a .cmd on Windows, which only a shell can start
  const npmOptions = { shell: process.platform === "win32" };

  if (!isGlobalInstall(npmOptions)) {
    console.error(
      `fluxzy ${status.latestVersion} is available, but this is not a global npm install. ` +
        `Update ${PACKAGE} with the package manager of the project it belongs to.`
    );
    process.exit(1);
  }

  // With --json, standard output is kept for the final status
  const install = spawnSync("npm", ["install", "-g", `${PACKAGE}@latest`], {
    ...npmOptions,
    stdio: ["inherit", json ? 2 : "inherit", "inherit"],
  });

  if (install.status !== 0) {
    console.error(`\`npm install -g ${PACKAGE}@latest\` failed`);
    process.exit(install.status || 1);
  }

  console.log(
    json
      ? JSON.stringify({ ...status, updated: true }, null, 2)
      : `Updated fluxzy ${status.currentVersion} -> ${status.latestVersion}`
  );
  process.exit(0);
}

const HELP_OR_CHECK = ["--check", "--help", "-h", "-?"];

if (args[0] === "update" && !args.some((a) => HELP_OR_CHECK.includes(a))) {
  update();
}

try {
  const result = execFileSync(binPath, args, {
    stdio: "inherit",
    env,
  });
} catch (err) {
  if (err.status !== null) {
    process.exit(err.status);
  }
  throw err;
}
