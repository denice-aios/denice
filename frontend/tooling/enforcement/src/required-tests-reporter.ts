import type { Reporter, TestModule } from 'vitest/node';
import { policy } from './policy.ts';

/** The gate requires every declared suite and every collected test to complete. */
export class RequiredTestsReporter implements Reporter {
  onTestRunEnd(modules: readonly TestModule[]): void {
    const failures: string[] = [];
    for (const file of policy.requiredTests) {
      const module = modules.find(item => item.relativeModuleId === file);
      if (module === undefined || [...module.children.allTests()].length === 0) failures.push(`Required test file did not run: ${file}`);
    }
    for (const module of modules) {
      for (const test of module.children.allTests()) {
        if (test.result().state !== 'passed') failures.push(`Test did not pass: ${module.relativeModuleId}: ${test.name} (${test.result().state})`);
      }
    }
    if (failures.length > 0) {
      console.error(failures.join('\n'));
      process.exitCode = 1;
    }
  }
}
