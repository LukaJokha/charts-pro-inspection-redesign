/** MOB-01 (Jest part): GoPro connection, capture and upload logic against the fake GoPro. */
module.exports = {
  preset: "jest-expo",
  testMatch: ["<rootDir>/test/**/*.test.ts?(x)"],
  transformIgnorePatterns: [
    "node_modules/(?!((jest-)?react-native|@react-native(-community)?|expo(nent)?|@expo(nent)?/.*|react-navigation|@react-navigation/.*|@noble/.*|react-native-svg|react-native-ble-plx|react-native-wifi-reborn))",
  ],
};
