import { AST_NODE_TYPES, ASTUtils } from '@typescript-eslint/utils';
import type { TSESLint, TSESTree } from '@typescript-eslint/utils';

/** Resolve the actual lexical import, including aliases and shadowing. */
export function importedBinding(source: TSESLint.SourceCode, node: TSESTree.Identifier | TSESTree.JSXIdentifier) {
  const binding = ASTUtils.findVariable(source.getScope(node), node.name);
  for (const definition of binding?.defs ?? []) {
    if (definition.parent?.type !== AST_NODE_TYPES.ImportDeclaration) continue;
    const specifier = definition.node;
    if (specifier.type === AST_NODE_TYPES.ImportSpecifier) {
      const imported = specifier.imported;
      return { source: definition.parent.source.value, name: imported.type === AST_NODE_TYPES.Identifier ? imported.name : imported.value };
    }
    if (specifier.type === AST_NODE_TYPES.ImportNamespaceSpecifier) return { source: definition.parent.source.value, name: '*' };
    if (specifier.type === AST_NODE_TYPES.ImportDefaultSpecifier) return { source: definition.parent.source.value, name: 'default' };
  }
  return undefined;
}
