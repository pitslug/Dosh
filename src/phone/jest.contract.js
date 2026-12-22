// For both test projects (Android's and the web's): what the recorder (src/contractWatch.ts) must see through.

// Two answers alike are compared field by field and joined, which would count as the app reading every field (src/contractWatch.ts).
const { QueryClient } = require('@tanstack/react-query');
const given = QueryClient.prototype.defaultQueryOptions;
QueryClient.prototype.defaultQueryOptions = function (options) { return { ...given.call(this, options), structuralSharing: false }; };
// The two places that copy an answer whole, so that what is read of the copy is seen too: the month a write answers, put in the
// cache, and the groups without their hidden categories.
const put = QueryClient.prototype.setQueryData;
QueryClient.prototype.setQueryData = function (key, value, ...rest) { return put.call(this, key, require('./src/contractWatch').followedCopy(value), ...rest); };
jest.mock('../web/src/budget/logic', () => {
  const real = jest.requireActual('../web/src/budget/logic');
  return { ...real, visibleGroups: (groups) => require('./src/contractWatch').followed(groups, () => real.visibleGroups(groups)) };
});
