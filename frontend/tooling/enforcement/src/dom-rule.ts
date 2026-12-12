import globals from 'globals';
import type ts from 'typescript';
import { AST_NODE_TYPES, ASTUtils, ESLintUtils } from '@typescript-eslint/utils';
import type { TSESTree } from '@typescript-eslint/utils';
import { importedBinding } from './bindings';
import { createRule } from './rule';
import { isApplication, policy, relativeFile } from './policy';

// These are capabilities, not property-name bans. Derived DOM interfaces and aliases
// inherit the restriction, regardless of how a property or method is spelled.
const capabilityRoots = new Set([
  'Node', 'EventTarget', 'Window', 'CSSStyleDeclaration', 'StyleSheet', 'CSSRule',
  'DOMTokenList', 'NamedNodeMap', 'DOMStringMap', 'StylePropertyMapReadOnly',
]);

export const domRule = createRule({
  name: 'dom-capabilities',
  meta: {
    type: 'problem', docs: { description: 'Keep DOM/CSS handles behind declared runtime ownership, including aliases and computed access.' },
    schema: [], defaultOptions: [],
    messages: { capability: 'DOM/CSS handles require an explicitly approved owner capability. Render through React and use the owning stylesheet.', ref: 'No component DOM ref capability is declared. A new ref capability requires approval of its owner and interface.', event: 'Current event handlers use captured application state. Receiving a browser event requires approval of its owner capability.' },
  },
  create(context) {
    const file = relativeFile(context.filename);
    if (!(isApplication(file) && file.includes('/src/')) && !file.startsWith('packages/ui/src/')) return {};
    const services = ESLintUtils.getParserServices(context);
    const checker = services.program.getTypeChecker();
    const cache = new Map<ts.Type, boolean>();
    function isCapability(type: ts.Type, visited = new Set<ts.Type>()): boolean {
      const cached = cache.get(type);
      if (cached !== undefined) return cached;
      if (visited.has(type)) return false;
      visited.add(type);
      const symbol = type.getSymbol();
      const isRoot = symbol !== undefined && capabilityRoots.has(symbol.name) && (symbol.declarations ?? []).some(declaration => /\/lib\.dom(?:\.iterable)?\.d\.ts$/u.test(declaration.getSourceFile().fileName));
      const children = type.isUnionOrIntersection() ? type.types : type.isClassOrInterface() ? checker.getBaseTypes(type) : [];
      const constraint = type.getConstraint();
      const result = isRoot || children.some(child => isCapability(child, visited)) || (constraint !== undefined && isCapability(constraint, visited));
      cache.set(type, result);
      return result;
    }
    function capability(node: TSESTree.Node): boolean {
      return isCapability(services.getTypeAtLocation(node));
    }
    function rootLookup(node: TSESTree.Node): boolean {
      if (file !== policy.runtime || node.type !== AST_NODE_TYPES.CallExpression || node.callee.type !== AST_NODE_TYPES.MemberExpression) return false;
      const member = node.callee;
      if (member.computed || member.object.type !== AST_NODE_TYPES.Identifier || member.object.name !== 'document' || member.property.type !== AST_NODE_TYPES.Identifier || member.property.name !== 'getElementById') return false;
      const binding = ASTUtils.findVariable(context.sourceCode.getScope(member.object), 'document');
      return binding?.defs.length === 0 && node.arguments.length === 1 && node.arguments[0]?.type === AST_NODE_TYPES.Literal && node.arguments[0].value === 'root';
    }
    function permittedRuntimeUse(node: TSESTree.Node): boolean {
      if (file !== policy.runtime) return false;
      if (rootLookup(node)) return true;
      const parent = node.parent;
      if (parent === undefined) return false;
      if (parent.type === AST_NODE_TYPES.MemberExpression && rootLookup(parent.parent)) return true;
      if (node.type === AST_NODE_TYPES.MemberExpression && rootLookup(parent)) return true;
      if (parent.type === AST_NODE_TYPES.BinaryExpression) return parent.operator === '===' || parent.operator === '!==';
      if (parent.type === AST_NODE_TYPES.CallExpression && parent.arguments.length === 1 && parent.callee.type === AST_NODE_TYPES.Identifier) {
        const binding = importedBinding(context.sourceCode, parent.callee);
        return binding?.source === 'react-dom/client' && binding.name === 'createRoot';
      }
      return false;
    }
    function inspect(node: TSESTree.Node): void {
      if (capability(node) && !permittedRuntimeUse(node)) context.report({ node, messageId: 'capability' });
    }
    return {
      Identifier(node) {
        const binding = ASTUtils.findVariable(context.sourceCode.getScope(node), node.name);
        const reference = binding?.references.find(item => item.identifier === node && item.init !== true && item.isValueReference);
        if (reference === undefined) return;
        const browserGlobal = binding?.defs.length === 0 && Object.hasOwn(globals.browser, node.name) && !Object.hasOwn(globals.es2026, node.name);
        if (browserGlobal && !permittedRuntimeUse(node)) context.report({ node, messageId: 'capability' });
        else inspect(node);
      },
      MemberExpression(node) {
        if ((capability(node.object) || capability(node)) && !permittedRuntimeUse(node)) context.report({ node, messageId: 'capability' });
      },
      CallExpression: inspect,
      NewExpression: inspect,
      JSXAttribute(node) {
        if (node.name.type !== AST_NODE_TYPES.JSXIdentifier) return;
        if (node.name.name === 'ref') context.report({ node, messageId: 'ref' });
        if (/^on[A-Z]/u.test(node.name.name) && node.value?.type === AST_NODE_TYPES.JSXExpressionContainer) {
          const callbacks = services.getTypeAtLocation(node.value.expression).getCallSignatures();
          if (callbacks.some(callback => callback.parameters.length > 0)) context.report({ node, messageId: 'event' });
        }
      },
    };
  },
});
