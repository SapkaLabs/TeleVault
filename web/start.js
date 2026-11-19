const takeBootstrap = (() => {
  let code = location.hash.slice(1);
  if (location.hash) history.replaceState(null, "", location.pathname);
  return () => {
    const bootstrap = code;
    code = "";
    return bootstrap;
  };
})();
