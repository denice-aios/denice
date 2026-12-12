import { readFile } from 'node:fs/promises';
import path from 'node:path';
import stylelint from 'stylelint';
import { sourceFiles } from './files';

for (const application of ['design-guide', 'production']) {
  const root = path.resolve('apps', application, 'dist');
  const files = await sourceFiles(root);
  if (!files.includes('index.html') || !files.some(file => file.endsWith('.js')) || !files.some(file => file.endsWith('.css'))) throw new Error(`Missing ${application} build artifacts`);
  for (const file of files.filter(file => file.endsWith('.css'))) {
    const result = await stylelint.lint({
      code: await readFile(path.join(root, file), 'utf8'), codeFilename: file,
      config: { rules: { 'property-no-unknown': true, 'declaration-property-value-no-unknown': true, 'block-no-empty': true, 'no-invalid-double-slash-comments': true, 'selector-pseudo-class-no-unknown': true, 'at-rule-no-unknown': true } },
    });
    if (result.errored || result.results.some(entry => entry.warnings.length > 0)) throw new Error(JSON.stringify(result.results));
  }
}
console.log('Both built applications have HTML, JavaScript and valid CSS.');
