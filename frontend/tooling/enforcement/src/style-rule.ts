import { AST_NODE_TYPES } from '@typescript-eslint/utils';
import type { TSESTree } from '@typescript-eslint/utils';
import path from 'node:path';
import { importedBinding } from './bindings';
import { createRule } from './rule';
import { policy, relativeFile } from './policy';

export const styleRule = createRule({
  name: 'typed-styles',
  meta: {
    type: 'problem', docs: { description: 'Style values use declared tokens or explicitly approved structural constants.' },
    schema: [], defaultOptions: [],
    messages: { value: 'Use an explicit style object with approved structural constants or imported foundation tokens.' },
  },
  create(context) {
    const file = relativeFile(context.filename);
    if (!file.endsWith('.css.ts') || file === policy.tokens) return {};
    function isToken(node: TSESTree.Node): boolean {
      if (node.type === AST_NODE_TYPES.MemberExpression && !node.computed) return isToken(node.object);
      if (node.type !== AST_NODE_TYPES.Identifier) return false;
      const binding = importedBinding(context.sourceCode, node);
      if (binding === undefined || !binding.source.startsWith('.')) return false;
      return `${path.posix.normalize(path.posix.join(path.posix.dirname(file), binding.source))}.ts` === policy.tokens;
    }
    return {
      CallExpression(node) {
        if (node.callee.type !== AST_NODE_TYPES.Identifier) { context.report({ node, messageId: 'value' }); return; }
        const binding = importedBinding(context.sourceCode, node.callee);
        if (binding?.source !== '@vanilla-extract/css' || binding.name !== 'style' || node.arguments.length !== 1 || node.arguments[0]?.type !== AST_NODE_TYPES.ObjectExpression) context.report({ node, messageId: 'value' });
      },
      Property(node) {
        if (node.computed) { context.report({ node, messageId: 'value' }); return; }
        if (node.value.type === AST_NODE_TYPES.ObjectExpression || isToken(node.value)) return;
        const key = node.key.type === AST_NODE_TYPES.Identifier ? node.key.name : undefined;
        const value = node.value;
        const owned = Object.entries(policy.componentStyles).find(([owner]) => owner === file)?.[1] ?? {};
        const structural = Object.entries({ ...policy.structuralStyles, ...owned }).find(([name]) => name === key);
        if (value.type !== AST_NODE_TYPES.Literal || structural === undefined || !structural[1].some(allowed => allowed === value.value)) context.report({ node, messageId: 'value' });
      },
      SpreadElement(node) { context.report({ node, messageId: 'value' }); },
    };
  },
});
