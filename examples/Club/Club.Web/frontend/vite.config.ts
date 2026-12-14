import { defineConfig } from 'vite'

export default defineConfig({
    build: {
        // Plumb finds the built files of an entry in it
        manifest: true,
        // no index.html: the pages are RazorSlices, this is what their <head> loads
        rolldownOptions: { input: 'src/main.ts' },
    },
    server: {
        // `npm run dev`, with Assets__DevServer=http://localhost:5173 for the app
        origin: 'http://localhost:5173',
        cors: { origin: 'http://localhost:5290' },
    },
})
