import { defineConfig } from "vite";
import react from "@vitejs/plugin-react";

// In development the ASP.NET Core API runs on :5080 and Vite proxies /api to it,
// so the auth cookie stays same-origin. In production the API host serves dist/.
const api = process.env.API_URL ?? "http://localhost:5080";

export default defineConfig({
  plugins: [react()],
  server: {
    port: 5173,
    strictPort: true,
    proxy: {
      "/api": { target: api },
      "/openapi": { target: api },
    },
  },
  // No source maps: dist/ is served publicly by the API, and they would publish the whole source.
  build: { outDir: "dist", sourcemap: false },
});
