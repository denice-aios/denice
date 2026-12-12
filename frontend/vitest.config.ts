import { RequiredTestsReporter } from './tooling/enforcement/src/required-tests-reporter.ts';
import { defineConfig } from 'vitest/config';
import { vanillaExtractPlugin } from '@vanilla-extract/vite-plugin';

export default defineConfig({
  plugins: [vanillaExtractPlugin()],
  test: {
    include: ['tooling/enforcement/tests/**/*.test.ts', 'packages/ui/tests/**/*.test.tsx'],
    environment: 'jsdom',
    passWithNoTests: false,
    allowOnly: false,
    reporters: ['default', new RequiredTestsReporter()],
  },
});
