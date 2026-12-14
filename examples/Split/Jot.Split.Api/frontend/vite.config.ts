import { defineConfig } from 'vite'

export default defineConfig({
    build: {
        // Plumb reads it to know which files carry a hash, and may be kept by the browser
        manifest: true,
    },
    server: {
        // `npm run dev` serves the app with hot reload; the API stays with `dotnet run --urls http://localhost:5280`
        proxy: { '/api': 'http://localhost:5280' },
    },
})
