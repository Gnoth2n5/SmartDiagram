import fs from 'node:fs';
import { defineConfig } from '@playwright/test';

const localChrome = '/home/v25050017/.local/bin/google-chrome';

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
      executablePath: fs.existsSync(localChrome) ? localChrome : undefined,
      args: ['--no-sandbox', '--disable-dev-shm-usage'],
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
