// Expo's default Metro config detects the npm workspace and watches the monorepo root,
// so @inspection/shared (TypeScript source) and /fixtures resolve.
const { getDefaultConfig } = require("expo/metro-config");
module.exports = getDefaultConfig(__dirname);
