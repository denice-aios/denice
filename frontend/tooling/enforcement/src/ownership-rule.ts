import path from 'node:path';
import type { TSESTree } from '@typescript-eslint/utils';
import { importedBinding } from './bindings';
import { AST_NODE_TYPES } from '@typescript-eslint/utils';
import { createRule } from './rule';
import { policy, relativeFile, styleOwner } from './policy';

const globalStyleAPIs = new Set(['globalStyle', 'globalFontFace', 'globalKeyframes', 'createGlobalTheme', 'createGlobalThemeContract']);
export const ownershipRule = createRule({
  name: 'ownership',
  meta: {
    type: 'problem', docs: { description: 'Keep style creation, global styles and DOM access in declared owners.' },
    schema: [], defaultOptions: [],
    messages: { owner: 'This operation belongs to its declared style or runtime owner.', export: 'Shared component exports must match the protected ownership policy.' },
  },
  create(context) {
    const file = relativeFile(context.filename);
    if (!file.startsWith('packages/ui/src/')) return {};
    const style = file.endsWith('.css.ts');
    const component = policy.components.find(owner => `${owner.directory}/${owner.entry}` === file);
    function ownsStyleImport(source: string): boolean {
      const resolved = path.posix.normalize(path.posix.join(path.posix.dirname(file), source));
      return source.startsWith('.') && styleOwner(resolved.endsWith('.ts') ? resolved : `${resolved}.ts`) === file;
    }
    function ownedClass(node: TSESTree.Node): boolean {
      if (node.type === AST_NODE_TYPES.Identifier) {
        const binding = importedBinding(context.sourceCode, node);
        return binding !== undefined && binding.name !== '*' && ownsStyleImport(binding.source);
      }
      if (node.type === AST_NODE_TYPES.MemberExpression && node.object.type === AST_NODE_TYPES.Identifier && (!node.computed || node.property.type === AST_NODE_TYPES.Literal)) {
        const binding = importedBinding(context.sourceCode, node.object);
        return binding?.name === '*' && ownsStyleImport(binding.source);
      }
      if (node.type === AST_NODE_TYPES.CallExpression) return ownedClass(node.callee);
      if (node.type === AST_NODE_TYPES.ConditionalExpression) return ownedClass(node.consequent) && ownedClass(node.alternate);
      return false;
    }
    function sharedComponent(node: TSESTree.JSXIdentifier): boolean {
      const binding = importedBinding(context.sourceCode, node);
      if (binding === undefined) return false;
      if (binding.source === 'react') return ['StrictMode', 'Fragment'].includes(binding.name);
      const resolved = path.posix.normalize(path.posix.join(path.posix.dirname(file), binding.source)).replace(/\.tsx?$/u, '');
      return policy.components.some(owner => binding.name === owner.name && resolved === `${owner.directory}/${owner.entry.replace(/\.tsx$/u, '')}`);
    }
    return {
      ImportDeclaration(node) {
        if (node.source.value.startsWith('@vanilla-extract/')) {
          if (!style) context.report({ node, messageId: 'owner' });
          for (const specifier of node.specifiers) {
            if (specifier.type !== AST_NODE_TYPES.ImportSpecifier) {
              context.report({ node: specifier, messageId: 'owner' });
            } else {
              const name = specifier.imported.type === AST_NODE_TYPES.Identifier ? specifier.imported.name : specifier.imported.value;
              if (globalStyleAPIs.has(name) && file !== policy.globalStyles) context.report({ node: specifier, messageId: 'owner' });
            }
          }
        }
      },
      JSXOpeningElement(node) {
        const name = node.name;
        if (name.type !== AST_NODE_TYPES.JSXIdentifier || (/^[a-z]/u.test(name.name) ? ['style', 'link', 'script', 'iframe', 'object', 'embed'].includes(name.name) : !sharedComponent(name))) context.report({ node, messageId: 'owner' });
      },
      JSXSpreadAttribute(node) { context.report({ node, messageId: 'owner' }); },
      JSXAttribute(node) {
        if (node.name.type === AST_NODE_TYPES.JSXIdentifier && ['style', 'css', 'dangerouslySetInnerHTML', 'srcDoc'].includes(node.name.name)) context.report({ node, messageId: 'owner' });
        if (node.name.type === AST_NODE_TYPES.JSXIdentifier && node.name.name === 'className' && (node.value?.type !== AST_NODE_TYPES.JSXExpressionContainer || !ownedClass(node.value.expression))) context.report({ node, messageId: 'owner' });
      },
      ExportNamedDeclaration(node) {
        if (component === undefined || node.exportKind === 'type') return;
        const declaration = node.declaration;
        if (declaration?.type === AST_NODE_TYPES.TSInterfaceDeclaration || declaration?.type === AST_NODE_TYPES.TSTypeAliasDeclaration) return;
        if (declaration?.type !== AST_NODE_TYPES.FunctionDeclaration || declaration.id?.name !== component.name) context.report({ node, messageId: 'export' });
      },
      ExportDefaultDeclaration(node) { context.report({ node, messageId: 'export' }); },
    };
  },
});
