import js from '@eslint/js';
import globals from 'globals';
import reactPlugin from 'eslint-plugin-react';
import reactHooks from 'eslint-plugin-react-hooks';
import reactRefresh from 'eslint-plugin-react-refresh';
import tseslint from '@typescript-eslint/eslint-plugin';
import tsparser from '@typescript-eslint/parser';

export default [
  {
    ignores: ['build/**', 'dist/**', 'node_modules/**', 'coverage/**'],
  },
  {
    files: ['src/**/*.{js,jsx,ts,tsx}', 'browser-tests/**/*.{ts,tsx}', 'app-smoke/**/*.ts', 'playwright.config.ts', 'playwright.reader.config.ts', 'playwright.app.config.ts', 'vite.browser.config.ts'],
    languageOptions: {
      ecmaVersion: 2022,
      sourceType: 'module',
      parser: tsparser,
      parserOptions: {
        ecmaFeatures: { jsx: true },
      },
      globals: {
        ...globals.browser,
        ...globals.node,
        ...globals.es2022,
      },
    },
    plugins: {
      react: reactPlugin,
      'react-hooks': reactHooks,
      'react-refresh': reactRefresh,
      '@typescript-eslint': tseslint,
    },
    settings: {
      react: { version: 'detect' },
    },
    rules: {
      ...js.configs.recommended.rules,
      ...reactPlugin.configs.recommended.rules,
      ...reactHooks.configs.recommended.rules,
      'react/react-in-jsx-scope': 'off',
      'react/prop-types': 'off',
      'react/no-unescaped-entities': 'off',
      'no-unused-vars': 'off',
      'react-refresh/only-export-components': ['warn', { allowConstantExport: true }],
      // eslint-plugin-react-hooks 7 turned the React Compiler checks on in `recommended`.
      // They flag 45 existing places (mostly setState in an effect) that are real advice
      // but need per-component review, not a sweeping rewrite: keep the upgrade's other
      // fixes enforced and let these surface as warnings until they're worked through.
      // `npm run lint` caps warnings at today's count, so the debt can shrink but a NEW
      // violation fails the build — lower the cap in package.json as they get fixed.
      'react-hooks/set-state-in-effect': 'warn',
      'react-hooks/preserve-manual-memoization': 'warn',
      'react-hooks/refs': 'warn',
      'react-hooks/purity': 'warn',
    },
  },
  {
    // tsc --noEmit handles undefined identifier checks; ESLint's no-undef can't
    // see TS-only types (RequestInit, React namespace, etc.).
    files: ['src/**/*.{ts,tsx}', 'browser-tests/**/*.{ts,tsx}', 'app-smoke/**/*.ts', 'playwright.config.ts', 'playwright.app.config.ts', 'vite.browser.config.ts'],
    rules: {
      'no-undef': 'off',
    },
  },
  {
    files: [
      'src/**/__tests__/**/*.{js,jsx,ts,tsx}',
      'src/**/*.{test,spec}.{js,jsx,ts,tsx}',
    ],
    languageOptions: {
      globals: {
        describe: 'readonly',
        it: 'readonly',
        test: 'readonly',
        expect: 'readonly',
        vi: 'readonly',
        beforeEach: 'readonly',
        afterEach: 'readonly',
        beforeAll: 'readonly',
        afterAll: 'readonly',
        suite: 'readonly',
      },
    },
  },
  {
    files: ['scripts/run-app-smoke.mjs'],
    languageOptions: { globals: globals.node },
    rules: js.configs.recommended.rules,
  },
];
