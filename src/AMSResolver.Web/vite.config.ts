import { defineConfig } from "vite"
import react from "@vitejs/plugin-react"
import tailwind from "@tailwindcss/vite"

export default defineConfig({
  base: "/monitor/",
  plugins: [react(), tailwind()],
  server: {
    host: "127.0.0.1",
    proxy: {
      "/api": process.env.AMSRESOLVER_API ?? "http://127.0.0.1:8780",
      "/prototype.html": process.env.AMSRESOLVER_API ?? "http://127.0.0.1:8780",
    },
  },
})
