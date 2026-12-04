import fs from 'node:fs';
import os from 'node:os';
import path from 'node:path';
import { chromium, defineConfig } from '@playwright/test';

function resolveChromeExecutable(): string | undefined {
  const customPath = process.env.PLAYWRIGHT_CHROME_PATH;
  if (customPath && fs.existsSync(customPath)) {
    return customPath;
  }

  // Prefer Playwright's own managed Chromium when installed on the current machine.
  const managedPath = chromium.executablePath();
  if (managedPath && fs.existsSync(managedPath)) {
    return undefined;
  }

  // Fallback to common Linux/WSL Chrome or Chromium locations.
  const candidates = [
    path.join(os.homedir(), '.local/bin/google-chrome'),
    '/usr/local/bin/google-chrome',
    '/usr/local/bin/chromium',
    '/usr/bin/google-chrome',
    '/usr/bin/chromium',
    '/usr/bin/chromium-browser',
  ];

  return candidates.find((candidate) => fs.existsSync(candidate));
}

export default defineConfig({
  testDir: './e2e',
  fullyParallel: false,
  workers: 1,
  retries: 0,
  reporter: [['list']],
  use: {
    baseURL: 'http://localhost:5050',
    viewport: { width: 1440, height: 900 },
    headless: true,
    launchOptions: {
      executablePath: resolveChromeExecutable(),
      args: process.platform === 'linux' ? ['--no-sandbox', '--disable-dev-shm-usage'] : [],
    },
  },
  webServer: {
    command:
      'dotnet run --project ../backend/SmartDiagram.Api/SmartDiagram.Api.csproj --no-launch-profile --urls http://localhost:5050',
    url: 'http://localhost:5050/api/health',
    reuseExistingServer: !process.env.CI,
    timeout: 60000,
  },
});
