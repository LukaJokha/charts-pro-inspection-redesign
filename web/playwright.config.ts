import { defineConfig } from "@playwright/test";

// INT-01-WEB. By default it starts (or reuses) the API on :5080 and Vite on :5173;
// the database must be running (docker compose up -d db).
// Against the Docker Compose stack instead: BASE_URL=http://localhost:8080 npx playwright test
// PW_CHANNEL=msedge (or chrome) uses an installed browser instead of Playwright's Chromium.
const baseURL = process.env.BASE_URL ?? "http://localhost:5173";

export default defineConfig({
  testDir: "e2e",
  timeout: 180_000,
  expect: { timeout: 30_000 },
  workers: 1,
  reporter: [["list"], ["html", { open: "never" }]],
  use: {
    baseURL,
    actionTimeout: 30_000, // a button that is not there fails the test now, not after three minutes
    channel: process.env.PW_CHANNEL || undefined,
    trace: "retain-on-failure",
    screenshot: "only-on-failure",
  },
  webServer: process.env.BASE_URL
    ? undefined
    : [
        {
          command: "dotnet run --project ../backend/Inspection.Api --launch-profile http",
          url: "http://localhost:5080/api/v1/health",
          reuseExistingServer: true,
          timeout: 240_000,
          env: { MSBuildEnableWorkloadResolver: "false" },
        },
        { command: "npm run dev", url: "http://localhost:5173", reuseExistingServer: true, timeout: 60_000 },
      ],
});
