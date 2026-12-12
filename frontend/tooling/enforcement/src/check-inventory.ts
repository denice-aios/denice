import { createHash } from 'node:crypto';
import { readFile } from 'node:fs/promises';
import path from 'node:path';
import ts from 'typescript';
import { TSESLint } from '@typescript-eslint/utils';
import { sourceFiles } from './files';
import { inventoryErrors } from './inventory';
import { policy } from './policy';

function isError(setting: unknown): boolean {
  const severity: unknown = Array.isArray(setting) ? setting[0] : setting;
  return severity === 2 || severity === 'error';
}

const root = process.cwd();
const files = await sourceFiles(root);
const errors = inventoryErrors(files);
for (const [file, expected] of Object.entries(policy.entryHtml)) {
  const actual = createHash('sha256').update(await readFile(file)).digest('hex');
  if (actual !== expected) errors.push(`Entry HTML changed outside the protected bootstrap policy: ${file}`);
}
for (const file of policy.requiredTests) if (!files.includes(file)) errors.push(`Missing required tests: ${file}`);
const configFile = ts.readConfigFile('tsconfig.json', file => ts.sys.readFile(file));
if (configFile.error !== undefined) throw new Error(ts.flattenDiagnosticMessageText(configFile.error.messageText, '\n'));
const configuration = ts.parseJsonConfigFileContent(configFile.config, ts.sys, root);
if (configuration.errors.length > 0) throw new Error(configuration.errors.map(error => ts.flattenDiagnosticMessageText(error.messageText, '\n')).join('\n'));
if (configuration.options.strict !== true || configuration.options.allowJs === true || configuration.options.skipLibCheck === true) errors.push('Required strict TypeScript settings changed');
const included = new Set(configuration.fileNames.map(file => path.resolve(file)));
const eslint = new TSESLint.ESLint({ cwd: root });
for (const file of files.filter(file => /\.tsx?$/u.test(file))) {
  if (!included.has(path.resolve(file))) errors.push(`Source excluded from TypeScript: ${file}`);
  const effective = await eslint.calculateConfigForFile(path.resolve(file));
  if (await eslint.isPathIgnored(file) || !isError(effective.rules?.['architecture/no-suppression'])) errors.push(`Source excluded from required ESLint configuration: ${file}`);
  if (file.startsWith('apps/') || file.startsWith('packages/ui/src/')) {
    for (const rule of ['dom-capabilities', 'shared-composition', 'public-ui-imports', 'ownership', 'typed-styles', 'registered-screens']) {
      if (!isError(effective.rules?.[`architecture/${rule}`])) errors.push(`Required architecture rule weakened: ${file} ${rule}`);
    }
  }
  const content = await readFile(file, 'utf8');
  const source = ts.createSourceFile(file, content, ts.ScriptTarget.Latest, true);
  function visit(node: ts.Node): void {
    if (ts.isCallExpression(node) && ts.isPropertyAccessExpression(node.expression) && ['skip', 'todo', 'only', 'skipIf', 'runIf'].includes(node.expression.name.text)) errors.push(`Conditional, focused or skipped check: ${file}`);
    ts.forEachChild(node, visit);
  }
  visit(source);
}
if (errors.length > 0) throw new Error(errors.join('\n'));
console.log('Source inventory, required tests and effective lint/typecheck coverage passed.');
