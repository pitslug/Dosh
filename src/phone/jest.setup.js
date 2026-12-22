// A wait in a test ends as soon as what it waits for is there; the time is only for a slow machine that is doing other work.
require('@testing-library/react-native').configure({ asyncUtilTimeout: 8000 });
require('./jest.contract');
