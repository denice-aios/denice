import js from '@eslint/js';
import type { TSESLint } from '@typescript-eslint/utils';
import tseslint from 'typescript-eslint';
import react from 'eslint-plugin-react';
import hooks from 'eslint-plugin-react-hooks';
import accessibility from 'eslint-plugin-jsx-a11y';
import boundaries from 'eslint-plugin-boundaries';
import globals from 'globals';
import architecture from './tooling/enforcement/src/plugin';

export default [
  { ignores: ['**/node_modules/**', '**/dist/**', '**/coverage/**'] },
  ...[js.configs.recommended, ...tseslint.configs.strictTypeChecked].map(config => ({ ...config, files: ['**/*.ts', '**/*.tsx'] })),
  {
    files: ['**/*.ts', '**/*.tsx'],
    languageOptions: {
      parserOptions: { projectService: true, tsconfigRootDir: import.meta.dirname },
      globals: { ...globals.browser, ...globals.node },
    },
    linterOptions: { noInlineConfig: true, reportUnusedDisableDirectives: 'error' },
    plugins: { architecture },
    rules: {
      'architecture/no-suppression': 'error',
      '@typescript-eslint/ban-ts-comment': ['error', {
        'ts-ignore': true, 'ts-nocheck': true, 'ts-expect-error': true, 'ts-check': false,
      }],
      '@typescript-eslint/no-explicit-any': 'error',
      '@typescript-eslint/consistent-type-imports': 'error',
      '@typescript-eslint/consistent-type-assertions': ['error', { assertionStyle: 'never' }],
    },
  },
  {
    files: ['apps/**/*.{ts,tsx}', 'packages/ui/src/**/*.{ts,tsx}'],
    plugins: { react, 'react-hooks': hooks, 'jsx-a11y': accessibility, boundaries },
    settings: {
      react: { version: '19.3' },
      'import/resolver': { typescript: { project: './tsconfig.json' } },
      'boundaries/root-path': import.meta.dirname,
      'boundaries/elements': [
        { type: 'application', pattern: 'apps/*', capture: ['application'] },
        { type: 'ui', pattern: 'packages/ui' },
        { type: 'tooling', pattern: 'tooling/enforcement' },
      ],
    },
    rules: {
      ...react.configs.recommended.rules,
      ...react.configs['jsx-runtime'].rules,
      ...hooks.configs.recommended.rules,
      ...accessibility.configs.strict.rules,
      'react/prop-types': 'off',
      'react/no-unstable-nested-components': 'error',
      'react/no-array-index-key': 'error',
      'architecture/shared-composition': 'error',
      'architecture/dom-capabilities': 'error',
      'architecture/typed-styles': 'error',
      'architecture/ownership': 'error',
      'architecture/registered-screens': 'error',
      'architecture/public-ui-imports': 'error',
      'boundaries/no-unknown-files': 'error',
      'boundaries/no-unknown-dependencies': 'error',
      'boundaries/dependencies': ['error', {
        default: 'allow',
        policies: [{
          from: { element: { type: 'ui' } },
          disallow: { to: { element: { type: 'application' } } },
        }],
      }],
      'no-eval': 'error',
      'no-implied-eval': 'error',
      'no-new-func': 'error',
    },
  },
  {
    files: ['apps/**/src/**/*.{ts,tsx}', 'packages/ui/src/**/*.{ts,tsx}'],
    ignores: ['packages/ui/src/runtime.tsx'],
    rules: {
      'no-restricted-globals': ['error', 'document', 'window', 'globalThis', 'self', 'require', 'eval', 'Function', 'CSSStyleSheet', 'CSS', 'DOMParser', 'MutationObserver'],
    },
  },
] satisfies TSESLint.FlatConfig.ConfigArray;
