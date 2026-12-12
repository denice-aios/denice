import { ESLintUtils } from '@typescript-eslint/utils';

export const createRule = ESLintUtils.RuleCreator(
  name => `https://github.com/denice-aios/denice/blob/working/frontend/tooling/enforcement/README.md#${name}`,
);
