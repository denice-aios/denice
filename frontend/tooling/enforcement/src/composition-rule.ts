import { AST_NODE_TYPES } from '@typescript-eslint/utils';
import { importedBinding } from './bindings';
import { createRule } from './rule';
import { isApplication, policy, relativeFile } from './policy';

const stylingProps = new Set(['className', 'style', 'css', 'as', 'asChild', 'dangerouslySetInnerHTML']);

export const compositionRule = createRule({
  name: 'shared-composition',
  meta: {
    type: 'problem',
    docs: { description: 'Applications compose public shared components and cannot implement DOM or style overrides.' },
    schema: [],
    defaultOptions: [],
    messages: {
      component: 'Compose a public component from @denice/ui. New UI concepts belong with their approved shared owner.',
      override: 'Use the component’s typed API. Arbitrary styling and polymorphic markup overrides are not application APIs.',
      reference: 'ReferencePage accepts only title and sections content, with no children or caller layout/navigation.',
      spread: 'Pass explicit component props so ownership checks can inspect them.',
    },
  },
  create(context) {
    if (!isApplication(relativeFile(context.filename))) return {};
    return {
      JSXOpeningElement(node) {
        if (node.name.type !== AST_NODE_TYPES.JSXIdentifier) {
          context.report({ node, messageId: 'component' });
          return;
        }
        const binding = importedBinding(context.sourceCode, node.name);
        if (binding?.source === policy.uiPackage && binding.name === 'ReferencePage') {
          if (node.attributes.some(attribute => attribute.type !== AST_NODE_TYPES.JSXAttribute || attribute.name.type !== AST_NODE_TYPES.JSXIdentifier || !['title', 'sections'].includes(attribute.name.name)) || (node.parent.children.some(child => child.type !== AST_NODE_TYPES.JSXText || child.value.trim() !== ''))) context.report({ node, messageId: 'reference' });
        }
        if (binding?.source !== policy.uiPackage || !policy.components.some(owner => owner.name === binding.name)) context.report({ node, messageId: 'component' });
      },
      JSXAttribute(node) {
        if (node.name.type === AST_NODE_TYPES.JSXIdentifier && stylingProps.has(node.name.name)) {
          context.report({ node, messageId: 'override' });
        }
      },
      JSXSpreadAttribute(node) {
        context.report({ node, messageId: 'spread' });
      },
    };
  },
});
