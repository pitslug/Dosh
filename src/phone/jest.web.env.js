// jsdom leaves out what a browser has for asking a server (`Response`, `Headers`, `Request`, `structuredClone`), which
// the app builds answers with (src/session.ts) and the website's invented server copies with. They are the same in Node, so the web project's tests get Node's.
const { TestEnvironment } = require('jest-environment-jsdom');

module.exports = class WebEnvironment extends TestEnvironment {
  constructor(...args) {
    super(...args);
    for (const name of ['Response', 'Headers', 'Request', 'fetch', 'TextEncoder', 'TextDecoder', 'ReadableStream', 'structuredClone']) {
      if (this.global[name] === undefined) this.global[name] = globalThis[name];
    }
  }
};
