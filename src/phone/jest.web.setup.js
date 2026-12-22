// The web project (docs/SPEC.md 4.44): React Native for Web draws into jsdom, and the tests read it with the DOM's testing
// library. A wait ends as soon as what it waits for is there; the time is only for a slow machine doing other work.
require('@testing-library/react').configure({ asyncUtilTimeout: 8000 });
require('./jest.contract');
