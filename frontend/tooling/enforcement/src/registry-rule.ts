import path from 'node:path';
import { AST_NODE_TYPES, ASTUtils } from '@typescript-eslint/utils';
import type { TSESTree } from '@typescript-eslint/utils';
import { createRule } from './rule';
import { importedBinding } from './bindings';
import { isApplication, policy, relativeFile } from './policy';

function property(object: TSESTree.ObjectExpression, key: string) {
  return object.properties.find(item => item.type === AST_NODE_TYPES.Property && !item.computed && item.key.type === AST_NODE_TYPES.Identifier && item.key.name === key);
}
export const registryRule = createRule({
  name: 'registered-screens',
  meta: {
    type: 'problem', docs: { description: 'Require registered screens to render their declared shared composition.' },
    schema: [], defaultOptions: [],
    messages: { immutable: 'Declare the registry as const readonly ScreenDefinition[]. Its only value use is the checked mount call; mutations, aliases and reassignment are not registry APIs.', registry: 'Declare screens as literal records using the protected screen ID and its shared composition.', runtime: 'Only main.ts may call mountApplication with the local screens registry. Other UI exports are composed through JSX.' },
  },
  create(context) {
    const file = relativeFile(context.filename);
    if (!isApplication(file) || !file.includes('/src/')) return {};
    const application = file.split('/')[1];
    const registryFile = /^apps\/[^/]+\/src\/screens\.tsx?$/u.test(file);
    function validScreen(node: TSESTree.Node | null): boolean {
      if (node?.type !== AST_NODE_TYPES.ObjectExpression || node.properties.length !== 3) return false;
      const id = property(node, 'id');
      const title = property(node, 'title');
      const content = property(node, 'content');
      if (id?.type !== AST_NODE_TYPES.Property || id.value.type !== AST_NODE_TYPES.Literal || title?.type !== AST_NODE_TYPES.Property || title.value.type !== AST_NODE_TYPES.Literal || typeof title.value.value !== 'string') return false;
      const idValue = id.value.value;
      const owner = policy.screens.find(screen => screen.application === application && screen.id === idValue);
      if (owner === undefined || content?.type !== AST_NODE_TYPES.Property || content.value.type !== AST_NODE_TYPES.JSXElement) return false;
      const name = content.value.openingElement.name;
      if (name.type !== AST_NODE_TYPES.JSXIdentifier) return false;
      const binding = importedBinding(context.sourceCode, name);
      return binding?.source === policy.uiPackage && binding.name === owner.composition;
    }
    function isMountRegistryUse(node: TSESTree.Identifier): boolean {
      const field = node.parent;
      if (field.type !== AST_NODE_TYPES.Property || field.value !== node || field.computed || field.key.type !== AST_NODE_TYPES.Identifier || field.key.name !== 'screens') return false;
      const argument = field.parent;
      const call = argument.parent;
      if (argument.type !== AST_NODE_TYPES.ObjectExpression || call.type !== AST_NODE_TYPES.CallExpression || call.arguments[0] !== argument || call.callee.type !== AST_NODE_TYPES.Identifier || !file.endsWith('/src/main.ts')) return false;
      const mount = importedBinding(context.sourceCode, call.callee);
      return mount?.source === policy.uiPackage && mount.name === 'mountApplication';
    }
    function isReadonlyRegistry(node: TSESTree.VariableDeclarator): boolean {
      if (node.parent.kind !== 'const' || node.id.type !== AST_NODE_TYPES.Identifier) return false;
      const type = node.id.typeAnnotation?.typeAnnotation;
      if (type?.type !== AST_NODE_TYPES.TSTypeOperator || type.operator !== 'readonly' || type.typeAnnotation?.type !== AST_NODE_TYPES.TSArrayType) return false;
      const item = type.typeAnnotation.elementType;
      if (item.type !== AST_NODE_TYPES.TSTypeReference || item.typeName.type !== AST_NODE_TYPES.Identifier) return false;
      const binding = importedBinding(context.sourceCode, item.typeName);
      return binding?.source === policy.uiPackage && binding.name === 'ScreenDefinition';
    }
    return {
      Identifier(node) {
        const binding = importedBinding(context.sourceCode, node);
        if (binding?.source === policy.uiPackage && binding.name === 'mountApplication') {
          if (node.parent.type !== AST_NODE_TYPES.ImportSpecifier && !(node.parent.type === AST_NODE_TYPES.CallExpression && node.parent.callee === node)) context.report({ node, messageId: 'runtime' });
        }
        if (binding === undefined || !binding.source.startsWith('.')) return;
        const resolved = path.posix.normalize(path.posix.join(path.posix.dirname(file), binding.source)).replace(/\.tsx?$/u, '');
        if (resolved !== `apps/${application ?? ''}/src/screens`) return;
        const variable = ASTUtils.findVariable(context.sourceCode.getScope(node), node.name);
        if (!variable?.references.some(reference => reference.identifier === node)) return;
        if (binding.name !== 'screens' || !isMountRegistryUse(node)) context.report({ node, messageId: 'immutable' });
      },
      VariableDeclarator(node) {
        if (!registryFile || node.id.type !== AST_NODE_TYPES.Identifier || node.id.name !== 'screens') return;
        if (!isReadonlyRegistry(node)) context.report({ node, messageId: 'immutable' });
        const variable = ASTUtils.findVariable(context.sourceCode.getScope(node), node.id.name);
        for (const reference of variable?.references ?? []) {
          if (reference.identifier !== node.id) context.report({ node: reference.identifier, messageId: 'immutable' });
        }
        const initial = node.init;
        if (initial?.type !== AST_NODE_TYPES.ArrayExpression || !initial.elements.every(validScreen)) context.report({ node, messageId: 'registry' });
        else {
          const expected = policy.screens.filter(screen => screen.application === application).length;
          const ids = initial.elements.map(element => element?.type === AST_NODE_TYPES.ObjectExpression ? property(element, 'id') : undefined);
          const values = ids.map(id => id?.type === AST_NODE_TYPES.Property && id.value.type === AST_NODE_TYPES.Literal ? id.value.value : undefined);
          if (initial.elements.length !== expected || new Set(values).size !== values.length) context.report({ node, messageId: 'registry' });
        }
      },
      CallExpression(node) {
        if (node.callee.type !== AST_NODE_TYPES.Identifier) return;
        const binding = importedBinding(context.sourceCode, node.callee);
        if (binding?.source !== policy.uiPackage) return;
        const argument = node.arguments[0];
        const screens = argument?.type === AST_NODE_TYPES.ObjectExpression ? property(argument, 'screens') : undefined;
        const screensBinding = screens?.type === AST_NODE_TYPES.Property && screens.value.type === AST_NODE_TYPES.Identifier ? importedBinding(context.sourceCode, screens.value) : undefined;
        if (binding.name !== 'mountApplication' || !file.endsWith('/src/main.ts') || argument?.type !== AST_NODE_TYPES.ObjectExpression || argument.properties.length !== 2 || screensBinding?.source !== './screens' || screensBinding.name !== 'screens') context.report({ node, messageId: 'runtime' });
      },
      Program(node) {
        if (!registryFile) return;
        const declarations = node.body.filter(statement => statement.type === AST_NODE_TYPES.ExportNamedDeclaration && statement.declaration?.type === AST_NODE_TYPES.VariableDeclaration && statement.declaration.declarations.some(declaration => declaration.id.type === AST_NODE_TYPES.Identifier && declaration.id.name === 'screens'));
        if (declarations.length !== 1) context.report({ node, messageId: 'registry' });
      },
    };
  },
});
