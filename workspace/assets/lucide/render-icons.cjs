'use strict';

// Development-only rasterizer. The application embeds the generated PNG files;
// it has no dependency on Node.js, Playwright, or a browser at runtime.
const fs = require('node:fs');
const path = require('node:path');
const crypto = require('node:crypto');

function readOptions(argv) {
  const result = {};
  for (let i = 0; i < argv.length; i += 2) {
    const key = argv[i];
    if (!['--playwright', '--browser'].includes(key) || !argv[i + 1]) {
      throw new Error('Usage: node render-icons.cjs --playwright PACKAGE_DIRECTORY --browser BROWSER_EXE');
    }
    if (result[key]) throw new Error('Duplicate option: ' + key);
    result[key] = path.resolve(argv[i + 1]);
  }
  if (!result['--playwright'] || !result['--browser']) {
    throw new Error('Specify existing local Playwright and Chromium/Edge paths. This script does not install or download tools.');
  }
  return result;
}

function sha256(value) {
  return crypto.createHash('sha256').update(value).digest('hex').toUpperCase();
}

function readJson(file) {
  return JSON.parse(fs.readFileSync(file, 'utf8').replace(/^\uFEFF/, ''));
}

async function main() {
  const options = readOptions(process.argv.slice(2));
  const manifest = readJson(path.join(__dirname, 'SOURCES.json'));
  if (!/^[a-f0-9]{40}$/i.test(manifest.Commit) || !Array.isArray(manifest.Icons) || !manifest.Icons.length) {
    throw new Error('SOURCES.json requires a pinned commit and an icon list.');
  }
  if (sha256(fs.readFileSync(path.join(__dirname, 'LICENSE'))) !== manifest.LicenseSHA256.toUpperCase()) {
    throw new Error('The LICENSE hash differs from SOURCES.json.');
  }

  const names = new Set();
  const icons = manifest.Icons.map(icon => {
    if (!/^[a-z0-9]+(?:-[a-z0-9]+)*$/.test(icon.Name) || names.has(icon.Name)) {
      throw new Error('Invalid or duplicate icon name in SOURCES.json.');
    }
    names.add(icon.Name);
    const bytes = fs.readFileSync(path.join(__dirname, 'svg', icon.Name + '.svg'));
    if (sha256(bytes) !== icon.SHA256.toUpperCase()) {
      throw new Error('SVG hash mismatch: ' + icon.Name);
    }
    const source = bytes.toString('utf8').replace(/^\uFEFF/, '');
    if (!/<svg\b/.test(source) || !/viewBox="0 0 24 24"/.test(source) || !/currentColor/.test(source)) {
      throw new Error('Expected a 24-unit currentColor SVG: ' + icon.Name);
    }
    if (/<\s*(?:script|foreignObject|iframe|image|use|style)\b|\bon[a-z]+\s*=|\b(?:xlink:)?href\s*=|url\s*\(/i.test(source)) {
      throw new Error('The selected icon includes active or external SVG content: ' + icon.Name);
    }
    return { name: icon.Name, sourceHash: sha256(bytes), source: source.replace(/currentColor/g, '#000000') };
  });

  const svgNames = fs.readdirSync(path.join(__dirname, 'svg')).filter(name => name.endsWith('.svg')).sort();
  const expectedNames = icons.map(icon => icon.name + '.svg').sort();
  if (JSON.stringify(svgNames) !== JSON.stringify(expectedNames)) {
    throw new Error('The SVG directory and SOURCES.json contain different icon sets.');
  }

  const playwright = require(options['--playwright']);
  const playwrightVersion = readJson(path.join(options['--playwright'], 'package.json')).version;
  const outputDirectory = path.join(__dirname, 'png');
  fs.mkdirSync(outputDirectory, { recursive: true });
  const browser = await playwright.chromium.launch({
    executablePath: options['--browser'],
    headless: true,
    chromiumSandbox: true
  });
  try {
    const context = await browser.newContext({
      viewport: { width: 96, height: 96 },
      deviceScaleFactor: 1,
      javaScriptEnabled: false,
      colorScheme: 'light',
      reducedMotion: 'reduce'
    });
    // No navigation, downloads, extensions, or existing user profile are used.
    await context.route('**/*', route => route.abort());
    const page = await context.newPage();
    const rendered = [];
    for (const icon of icons) {
      await page.setContent(`<!doctype html><html><head>
        <meta http-equiv="Content-Security-Policy" content="default-src 'none'; style-src 'unsafe-inline'; base-uri 'none'; form-action 'none'">
        <style>html,body{margin:0;padding:0;width:96px;height:96px;overflow:hidden;background:transparent;color:#000000}svg{display:block;width:96px;height:96px}</style>
        </head><body>${icon.source}</body></html>`, { waitUntil: 'load' });
      const png = await page.screenshot({ type: 'png', omitBackground: true, animations: 'disabled', scale: 'css' });
      if (png.readUInt32BE(16) !== 96 || png.readUInt32BE(20) !== 96 || png[24] !== 8 || png[25] !== 6) {
        throw new Error('Expected a 96 x 96, 8-bit RGBA PNG: ' + icon.name);
      }
      fs.writeFileSync(path.join(outputDirectory, icon.name + '.png'), png);
      rendered.push({ Name: icon.name, SourceSHA256: icon.sourceHash, PNGSHA256: sha256(png), Bytes: png.length });
      process.stdout.write(icon.name + '.png: ' + png.length + ' bytes\n');
    }
    const report = {
      SchemaVersion: 1,
      GeneratedAtUtc: new Date().toISOString(),
      SourceCommit: manifest.Commit,
      Renderer: 'Chromium SVG rasterizer / Playwright page.screenshot',
      Tools: { Node: process.version, Playwright: playwrightVersion, Browser: browser.version() },
      Parameters: { Width: 96, Height: 96, DeviceScaleFactor: 1, CurrentColor: '#000000', Background: 'transparent', BitDepth: 8, PNGColorType: 6, JavaScriptEnabled: false, PageNetworkRequests: 'blocked' },
      Icons: rendered
    };
    fs.writeFileSync(path.join(__dirname, 'RENDERED.json'), JSON.stringify(report, null, 2) + '\n', 'utf8');
    process.stdout.write('Rendered ' + rendered.length + ' icons. Run verify-icons.py to check every pixel and source hash.\n');
  } finally {
    await browser.close();
  }
}

main().catch(error => {
  process.stderr.write(error.stack + '\n');
  process.exitCode = 1;
});
