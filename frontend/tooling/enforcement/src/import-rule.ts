import { AST_NODE_TYPES } from '@typescript-eslint/utils';
import path from 'node:path';
import type { TSESTree } from '@typescript-eslint/utils';
import { createRule } from './rule';
import { isApplication, policy, relativeFile, styleOwner } from './policy';

const forbiddenReactImports = new Set(['createElement', 'cloneElement', 'createFactory']);

export const importRule = createRule({
  name: 'public-ui-imports',
  meta: {
    type: 'problem',
    docs: { description: 'Enforce public UI imports, component style ownership and rendering ownership.' },
    schema: [],
    defaultOptions: [],
    messages: {
      private: 'Use @denice/ui public exports. UI implementation and styles are private.',
      renderer: 'Rendering and imperative element construction belong to the approved runtime owner.',
      styles: 'Only the owning shared component may import its style module.',
      dependency: 'This dependency is outside the declared application/shared-UI ownership boundary.',
      dynamic: 'Dynamic imports must be reviewed through a declared architectural boundary; use a static import here.',
    },
  },
  create(context) {
    const file = relativeFile(context.filename);
    const app = isApplication(file) && file.includes('/src/');
    const ui = file.startsWith('packages/ui/');
    if (!app && !ui) return {};
    function inspect(node: TSESTree.Node, source: string): void {
      const resolved = source.startsWith('.')
        ? path.posix.normalize(path.posix.join(path.posix.dirname(file), source))
        : source;
      if (app && (source.startsWith(`${policy.uiPackage}/`) || resolved.startsWith('packages/ui/'))) {
        context.report({ node, messageId: 'private' });
      }
      if (ui && (resolved.startsWith('apps/') || source.startsWith('@denice/design-guide') || source.startsWith('@denice/production'))) {
        context.report({ node, messageId: 'dependency' });
      }
      if (app && !(source === policy.uiPackage || source === 'react' || (source.startsWith('.') && resolved.startsWith(`apps/${file.split('/')[1] ?? ''}/src/`)))) context.report({ node, messageId: 'dependency' });
      if (ui && !(source.startsWith('.') && resolved.startsWith('packages/ui/src/') || source === 'react' || source === 'react-dom/client' || source.startsWith('@vanilla-extract/'))) context.report({ node, messageId: 'dependency' });
      if (source.startsWith('react-dom') && file !== policy.runtime) {
        context.report({ node, messageId: 'renderer' });
      }
      if (source.includes('.css')) {
        const normalized = resolved.endsWith('.css') ? `${resolved}.ts` : resolved;
        const ownsStyle = ui && styleOwner(normalized) === file;
        const usesTokens = ui && normalized === policy.tokens;
        const loadsTheme = file === policy.runtime && normalized === policy.globalStyles;
        if (!ownsStyle && !usesTokens && !loadsTheme) context.report({ node, messageId: 'styles' });
      }
      if (app && source.startsWith('@vanilla-extract/')) context.report({ node, messageId: 'styles' });
    }
    return {
      ImportDeclaration(node) {
        inspect(node, node.source.value);
        if ((app || ui) && node.importKind !== 'type' && node.source.value === 'react') {
          for (const specifier of node.specifiers) {
            if (specifier.type !== AST_NODE_TYPES.ImportSpecifier || forbiddenReactImports.has(specifier.imported.type === AST_NODE_TYPES.Identifier ? specifier.imported.name : specifier.imported.value)) {
              context.report({ node: specifier, messageId: 'renderer' });
            }
          }
        }
        if ((app || ui) && node.source.value.startsWith('react/')) context.report({ node, messageId: 'renderer' });
      },
      ExportNamedDeclaration(node) {
        if (node.source !== null) {
          inspect(node, node.source.value);
          if ((app || node.source.value === 'react') && node.exportKind !== 'type') context.report({ node, messageId: 'renderer' });
        }
      },
      ExportAllDeclaration(node) { inspect(node, node.source.value); if (app || node.source.value === 'react') context.report({ node, messageId: 'renderer' }); },
      ImportExpression(node) { context.report({ node, messageId: 'dynamic' }); },
      TSImportEqualsDeclaration(node) { context.report({ node, messageId: 'dynamic' }); },
    };
  },
});
