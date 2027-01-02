/// <reference types="vitest/config" />
import { defineConfig, transformWithOxc, type Plugin } from 'vite';
import react from '@vitejs/plugin-react';
import { VitePWA } from 'vite-plugin-pwa';

// CRA allowed JSX in .js files. Vite 8's Oxc transform skips .js by default and
// picks the parser from the extension, so JSX in a .js file is a parse error.
// Run src/**/*.js (today: only tests under src/__tests__) through Oxc as JSX first;
// the output is plain JS, which the rest of the pipeline handles as usual.
// Phase C renames .js -> .tsx as files are converted; drop this once none are left.
function jsxInJs(): Plugin {
  return {
    name: 'lingua-read:jsx-in-js',
    enforce: 'pre',
    transform: {
      filter: {
        id: { include: /[\\/]src[\\/][^?]*\.js(?:\?|$)/, exclude: /[\\/]node_modules[\\/]/ },
      },
      async handler(code, id) {
        const result = await transformWithOxc(code, id, {
          lang: 'jsx',
          jsx: { runtime: 'automatic' },
        });
        return { code: result.code, map: result.map };
      },
    },
  };
}

// Vite config replacing Create React App.
// - dev server stays on :3000 to match prior CRA setup (docker/nginx assume nothing here, but devs do)
// - build output dir is `build/` (matches Dockerfile: `COPY --from=build /app/build ./`)
// - assets nested under `static/` so nginx.conf's `location /static/` aggressive-cache rule keeps working
export default defineConfig({
  plugins: [
    jsxInJs(),
    react(),
    VitePWA({
      registerType: 'autoUpdate',
      filename: 'lingua-read-sw.js',
      // The service worker stays out of the dev server by default; flip this
      // (or `npm run dev -- --mode pwa-dev`) when debugging caching behavior.
      devOptions: { enabled: false },
      includeAssets: ['favicon.ico'],
      manifest: {
        name: 'LinguaRead',
        short_name: 'LinguaRead',
        description: 'Contextual language learning with SRS, audio lessons, and offline reading.',
        theme_color: '#0d6efd',
        background_color: '#ffffff',
        display: 'standalone',
        start_url: '/',
        scope: '/',
        icons: [
          { src: '/favicon.ico', sizes: '64x64 32x32 24x24 16x16', type: 'image/x-icon' },
          { src: '/logo192.png', sizes: '192x192', type: 'image/png' },
          { src: '/logo512.png', sizes: '512x512', type: 'image/png' },
          { src: '/logo512.png', sizes: '512x512', type: 'image/png', purpose: 'maskable' },
        ],
      },
      workbox: {
        // Static assets are precached by Workbox. Increase the size cap so the
        // larger React bundle from the migration fits.
        maximumFileSizeToCacheInBytes: 4 * 1024 * 1024,
        globPatterns: ['**/*.{js,css,html}', '**/bootstrap-icons-*.woff2', '**/literata-*.woff2'],
        // No NavigationRoute to the precached index.html (the plugin's default). With it, the
        // first page load after a deploy always started the previous build, and the page
        // reloaded itself seconds later once the new service worker took over. Page loads now
        // come from the network (first runtimeCaching entry below); the precached copy is the
        // offline fallback. registerServiceWorker.ts skips the reload when it isn't needed.
        navigateFallback: null,
        // The precache route runs first and would otherwise still answer `/` (the home
        // page) with the precached index.html.
        directoryIndex: null,
        // Custom runtime caching for page loads and the API surface.
        runtimeCaching: [
          {
            // Page loads of the SPA's routes, falling back to the precached shell when the
            // network fails (offline fails at once). The backend paths nginx proxies are
            // left alone: a failed download there must not turn into the app shell.
            // Serialized into sw.js, so the callback can't use anything from this file.
            //
            // No timeout: workbox-build allows networkTimeoutSeconds only with NetworkFirst,
            // whose cache would keep per-route copies of older builds' index.html. The
            // precached one always matches the chunks this service worker holds.
            urlPattern: ({ request, url }) =>
              request.mode === 'navigate' &&
              !/^\/(?:api|audio_lessons|audiobooks|epub_assets|hardcover-covers)(?:\/|$)/.test(url.pathname),
            handler: 'NetworkOnly',
            options: {
              precacheFallback: { fallbackURL: 'index.html' },
            },
          },
          {
            // Keep selected alternative fonts for disconnected lessons. Names are content-hashed.
            urlPattern: ({ request, url, sameOrigin }) => sameOrigin && request.destination === 'font' &&
              url.pathname.startsWith('/static/') && url.pathname.endsWith('.woff2'),
            handler: 'CacheFirst',
            options: { cacheName: 'lr-reader-fonts', expiration: { maxEntries: 64 } },
          },
          {
            // Text DTO/content reads are served fresh when
            // online and from cache (up to a week old) when offline.
            urlPattern: ({ request, url, sameOrigin }) => sameOrigin && !request.headers.has('X-LinguaRead-Protocol') &&
              /^\/api\/texts\/\d+(?:\/(?:content|srt))?$/i.test(url.pathname),
            handler: 'NetworkFirst',
            options: {
              cacheName: 'lr-text-content',
              networkTimeoutSeconds: 4,
              expiration: { maxEntries: 200, maxAgeSeconds: 60 * 60 * 24 * 7 },
              cacheableResponse: { statuses: [0, 200] },
            },
          },
          {
            urlPattern: ({ request, url, sameOrigin }) => sameOrigin && !request.headers.has('X-LinguaRead-Protocol') &&
              /^\/api\/texts\/\d+\/reader-vocabulary$/i.test(url.pathname) && !!url.searchParams.get('revision'),
            handler: 'NetworkFirst',
            options: {
              cacheName: 'lr-reader-vocabulary',
              networkTimeoutSeconds: 4,
              expiration: { maxEntries: 200, maxAgeSeconds: 60 * 60 * 24 * 7 },
              cacheableResponse: { statuses: [200] },
            },
          },
          {
            // Reader settings and saved vocabulary are needed with cached text DTOs.
            urlPattern: ({ request, url, sameOrigin }) => sameOrigin && !request.headers.has('X-LinguaRead-Protocol') &&
              /^\/api\/(?:languages\/\d+|words\/language\/\d+)$/i.test(url.pathname),
            handler: 'NetworkFirst',
            options: {
              cacheName: 'lr-reader-language',
              networkTimeoutSeconds: 4,
              expiration: { maxEntries: 100, maxAgeSeconds: 60 * 60 * 24 * 7 },
              cacheableResponse: { statuses: [200] },
            },
          },
          {
            // Book metadata + chapter list.
            urlPattern: ({ request, url, sameOrigin }) => sameOrigin && !request.headers.has('X-LinguaRead-Protocol') &&
              /^\/api\/books\/\d+$/i.test(url.pathname),
            handler: 'NetworkFirst',
            options: {
              cacheName: 'lr-book-meta',
              networkTimeoutSeconds: 4,
              expiration: { maxEntries: 100, maxAgeSeconds: 60 * 60 * 24 * 7 },
              cacheableResponse: { statuses: [0, 200] },
            },
          },
          {
            // SRS due queue — short stale window since it changes per grade.
            urlPattern: ({ request, url, sameOrigin }) => sameOrigin && !request.headers.has('X-LinguaRead-Protocol') &&
              url.pathname.toLowerCase() === '/api/srs/due',
            handler: 'NetworkFirst',
            options: {
              cacheName: 'lr-srs-due',
              networkTimeoutSeconds: 3,
              expiration: { maxEntries: 20, maxAgeSeconds: 60 },
              cacheableResponse: { statuses: [0, 200] },
            },
          },
          {
            // Streamed media uses server ranges. Explicit lesson downloads store
            // complete files in IndexedDB and play from a local Blob URL.
            urlPattern: /^.*\/(audio_lessons|audiobooks)\/.*$/,
            handler: 'NetworkOnly',
          },
        ],
      },
    }),
  ],
  server: {
    port: 3000,
    // Keep the proxy on this computer too: it can reach a password-free API.
    host: '127.0.0.1',
    open: false,
    // In production nginx serves the SPA and proxies /api to the API container, so the client
    // resolves its base URL to a relative '/api' (see utils/api/client.ts). Without this proxy the
    // dev server has nothing behind /api and every call 404s, which is why iterating used to mean
    // a full `docker compose up --build`. Point it at the API published by
    // docker-compose.override.yml (or a locally run `dotnet run`).
    proxy: {
      '/api': {
        target: process.env.VITE_DEV_API_TARGET || 'http://localhost:5000',
        changeOrigin: false,
        // Preserve the real caller so native password-free mode can reject a
        // remote client even if this dev server is explicitly exposed with --host.
        xfwd: true,
      },
      // Uploaded media (EPUB images, news photos, audio, covers), which nginx sends to the API too.
      '^/(audio_lessons|audiobooks|epub_assets|hardcover-covers)/': {
        target: process.env.VITE_DEV_API_TARGET || 'http://localhost:5000',
        changeOrigin: false,
        xfwd: true,
      },
    },
  },
  build: {
    outDir: 'build',
    assetsDir: 'static',
    // Don't ship sourcemaps to production: they roughly double the deploy size and
    // expose the full source. Flip to 'hidden' locally when debugging a prod build.
    sourcemap: false,
    // Never inline fonts as data: URIs. nginx's CSP (font-src 'self') blocks them, so the small
    // @fontsource subsets under the 4 KiB default were silently dropped in production. Other
    // assets keep Vite's default rule (undefined).
    assetsInlineLimit: (filePath) => (/\.(woff2?|ttf|otf|eot)$/i.test(filePath) ? false : undefined),
    // Vite 7+ defaults to the "Baseline Widely Available" set (Safari 16.4, Chrome 111,
    // Firefox 114 as of Vite 8). Keep the range Vite 5 targeted ('modules') so the
    // toolchain upgrade doesn't quietly drop older iOS/Android browsers.
    target: ['es2020', 'edge88', 'firefox78', 'chrome87', 'safari14'],
    rolldownOptions: {
      output: {
        // Split big, rarely-changing vendors into their own chunks so app-code
        // edits don't invalidate the browser's 1y-immutable cache for them
        // (nginx serves /static/ with immutable caching). Grouped by package
        // family, matched on the node_modules folder name. scripts/verify-build.mjs
        // asserts these three chunk names exist.
        codeSplitting: {
          groups: [
            {
              // Also the shared odds and ends that the eager entry graph needs, so they
              // don't strand it behind a lazy chunk: zustand and use-sync-external-store
              // (the store and API client use them; recharts' react-redux shares the shim),
              // and Oxc's transform helpers (class fields compiled for the Safari 14 target
              // emit _defineProperty). Left ungrouped, all of these landed in vendor-charts
              // and the first page load had to fetch that whole ~380 kB chunk to get them.
              // The helpers' module ids are virtual (\0@oxc-project+runtime@…), not paths
              // under node_modules, which is why they need their own alternative here.
              name: 'vendor-react',
              test: /(?:[\\/]node_modules[\\/](?:react|react-dom|scheduler|react-router|react-router-dom|zustand|use-sync-external-store)[\\/]|@oxc-project[+\\/]runtime)/,
            },
            {
              name: 'vendor-bootstrap',
              test: /[\\/]node_modules[\\/](react-bootstrap|bootstrap|@restart|@popperjs|dom-helpers|uncontrollable)[\\/]/,
            },
            {
              // Kept out of the first page load (scripts/verify-build.mjs enforces it), but
              // still in the Workbox precache below — so for a visitor with the service
              // worker installed these bytes are deferred to the background, not saved.
              name: 'vendor-charts',
              test: /[\\/]node_modules[\\/](recharts|d3-[^\\/]+|victory-vendor|decimal\.js-light|internmap)[\\/]/,
            },
          ],
        },
      },
    },
  },
  optimizeDeps: {
    // Dependency pre-bundling counterpart of jsxInJs() (was esbuildOptions.loader).
    rolldownOptions: {
      moduleTypes: { '.js': 'jsx' },
    },
  },
  test: {
    globals: true,
    environment: 'happy-dom',
    setupFiles: ['./src/setupTests.ts'],
    css: false,
    include: ['src/**/*.{test,spec}.{js,jsx,ts,tsx}', 'src/__tests__/**/*.{test,spec}.{js,jsx,ts,tsx}'],
    // Match Jest's modern fake-timer behavior. Vitest's default also mocks
    // queueMicrotask/nextTick/requestAnimationFrame, which breaks
    // @testing-library's `waitFor`/`findBy*` polling. shouldAdvanceTime lets
    // the fake clock tick forward with real wall-clock time so waitFor can
    // poll without the test calling advanceTimersByTime manually (matches
    // Jest's modern-timers behavior with @testing-library).
    fakeTimers: {
      toFake: [
        'setTimeout',
        'clearTimeout',
        'setInterval',
        'clearInterval',
        'setImmediate',
        'clearImmediate',
        'Date',
        'performance',
      ],
      shouldAdvanceTime: true,
      advanceTimeDelta: 20,
    },
  },
});
