// A wait in a test ends as soon as what it waits for is there; the time is only for a slow machine that is doing other work.
require('@testing-library/react-native').configure({ asyncUtilTimeout: 8000 });

// Two answers alike are compared field by field and joined, which would count as the app reading every field (src/contractWatch.ts).
const { QueryClient } = require('@tanstack/react-query');
const given = QueryClient.prototype.defaultQueryOptions;
QueryClient.prototype.defaultQueryOptions = function (options) { return { ...given.call(this, options), structuralSharing: false }; };
