import { defineConfig } from 'vite';
import { readFileSync, readdirSync } from 'node:fs';
import { join } from 'node:path';
import { fileURLToPath } from 'node:url';

// Preserve the actual upstream license texts for runtime dependencies, not just
// the SPDX label. Build-only dependencies are reviewed separately for distribution.
function runtimeNotices() {
  const root = fileURLToPath(new URL('.', import.meta.url));
  return {
    name: 'f5-runtime-license-notices',
    apply: 'build',
    generateBundle() {
      const lock = JSON.parse(readFileSync(join(root, 'package-lock.json'), 'utf8'));
      if (lock.lockfileVersion !== 3 || !lock.packages) throw Error('Unsupported npm lockfile');
      const entries = Object.entries(lock.packages).filter(([key, item]) => key && item.dev !== true)
        .sort(([a], [b]) => a.localeCompare(b, 'en'));
      if (!entries.length) throw Error('Missing npm runtime package inventory');
      const notices = [
        'F5 DeviceOps — Web runtime third-party notices',
        'These packages retain their upstream licenses. This is not a complete notice list for the Windows/.NET distribution.',
        'Source: installed packages matching package-lock.json.',
      ];
      for (const [key, entry] of entries) {
        if (!/^(?:node_modules\/(?:@[a-z0-9._-]+\/)?[a-z0-9._-]+)(?:\/node_modules\/(?:@[a-z0-9._-]+\/)?[a-z0-9._-]+)*$/i.test(key) ||
            key.split('/').some(part => part === '.' || part === '..')) throw Error('Unexpected npm runtime package path');
        const dir = join(root, key);
        const installed = JSON.parse(readFileSync(join(dir, 'package.json'), 'utf8'));
        if (typeof entry.version !== 'string' || installed.version !== entry.version ||
            typeof entry.license !== 'string' || installed.license !== entry.license) {
          throw Error('Runtime package metadata mismatch: ' + key);
        }
        const files = readdirSync(dir, { withFileTypes: true })
          .filter(file => file.isFile() && /^(?:licen[cs]e|copying|notice)(?:[._-].*)?$/i.test(file.name))
          .map(file => file.name).sort();
        if (!files.some(file => /^(?:licen[cs]e|copying)(?:[._-].*)?$/i.test(file)))
          throw Error('Missing upstream runtime license: ' + key);
        notices.push('\n' + key + ' @ ' + entry.version + ' (' + entry.license + ')');
        for (const name of files) {
          const value = readFileSync(join(dir, name), 'utf8');
          if (!value.trim() || value.includes('\0') || Buffer.byteLength(value) > 1024 * 1024)
            throw Error('Invalid runtime license text: ' + key + '/' + name);
          notices.push('\n--- ' + name + ' ---\n' + value);
        }
      }
      this.emitFile({ type: 'asset', fileName: 'THIRD-PARTY-NOTICES.txt', source: notices.join('\n') + '\n' });
    },
  };
}

export default defineConfig({
  base: '/react/',
  plugins: [runtimeNotices()],
  build: { outDir: 'dist', emptyOutDir: true, sourcemap: false },
  server: { host: '127.0.0.1', strictPort: true, proxy: { '/api': 'http://127.0.0.1:5275' } }
});
