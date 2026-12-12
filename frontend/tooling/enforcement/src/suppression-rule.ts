import { createRule } from './rule';

export const suppressionRule = createRule({
  name: 'no-suppression',
  meta: {
    type: 'problem',
    docs: { description: 'Reject suppression comments rather than merely ignoring them.' },
    schema: [],
    defaultOptions: [],
    messages: { suppression: 'Suppression changes require owner approval in the enforcement configuration, never a source comment.' },
  },
  create(context) {
    return {
      Program() {
        for (const comment of context.sourceCode.getAllComments()) {
          if (/(?:eslint-(?:disable|enable)|@ts-(?:ignore|nocheck|expect-error)|stylelint-disable|(?:v8|istanbul) ignore)/u.test(comment.value)) {
            context.report({ loc: comment.loc, messageId: 'suppression' });
          }
        }
      },
    };
  },
});
