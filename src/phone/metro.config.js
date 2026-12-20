// The app shares a few of the website's own files (docs/SPEC.md 4.41), so Metro also watches src/web/src. They import nothing
// from node_modules, so every package comes from this folder.
const path = require('node:path');
const { getDefaultConfig } = require('expo/metro-config');

const config = getDefaultConfig(__dirname);
config.watchFolders = [path.resolve(__dirname, '../web/src')];
config.resolver.nodeModulesPaths = [path.resolve(__dirname, 'node_modules')];
module.exports = config;
