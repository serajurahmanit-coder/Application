module.exports = {
  // Core routes must precede the generic Identity rule.
  '^/api/(customers|tickets|payments|reports)(?:/|$)': {
    target: 'http://localhost:5078',
    changeOrigin: true,
  },
  '/api/billing/**': {
    target: 'http://localhost:5078',
    changeOrigin: true,
  },
  '/api/admin/billing/**': {
    target: 'http://localhost:5078',
    changeOrigin: true,
  },
  '/api/**': {
    target: 'https://localhost:7141',
    secure: false,
    changeOrigin: true,
  },
  '/core/**': {
    target: 'http://localhost:5078',
    changeOrigin: true,
    rewrite: (path) => path.replace(/^\/core/, ''),
  },
};
