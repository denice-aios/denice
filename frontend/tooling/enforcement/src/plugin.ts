import { domRule } from './dom-rule';
import { styleRule } from './style-rule';
import { ownershipRule } from './ownership-rule';
import { registryRule } from './registry-rule';
import { compositionRule } from './composition-rule';
import { importRule } from './import-rule';
import { suppressionRule } from './suppression-rule';

export default {
  meta: { name: '@denice/eslint-plugin-architecture', version: '0.0.0' },
  rules: {
    'dom-capabilities': domRule,
    'typed-styles': styleRule,
    'ownership': ownershipRule,
    'registered-screens': registryRule,
    'shared-composition': compositionRule,
    'public-ui-imports': importRule,
    'no-suppression': suppressionRule,
  },
};
