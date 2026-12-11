// Gamavas Passport for Unity WebGL: calls the Gamavas script (sdk/pass.js) in the page. Replies go to
// the GamavasPassBridge object through SendMessage, as JSON.
var GamavasPassLib = {
  $GP: {
    pass: null,
    queue: [],
    send: function (method, data) {
      var json = JSON.stringify(data);
      if (typeof SendMessage === "function") SendMessage("GamavasPassBridge", method, json);
      else Module.SendMessage("GamavasPassBridge", method, json);
    },
    withPass: function (fn) {
      if (GP.pass) fn(GP.pass);
      else GP.queue.push(fn);
    },
    reply: function (id, promise) {
      Promise.resolve(promise).then(
        function (data) {
          GP.send("OnResult", { id: id, ok: true, data: data === undefined ? null : data });
        },
        function (error) {
          GP.send("OnResult", {
            id: id,
            ok: false,
            code: (error && error.code) || "error",
            message: (error && error.message) || String(error),
          });
        },
      );
    },
    // Browsers only open popups from a click. Unity handles input a frame later, which is still
    // inside the click's "transient activation" in current browsers, so go now when it's active;
    // otherwise run on the next click (GamavasSignInButton starts on press, so that's its release).
    onGesture: function (fn) {
      var activation = navigator.userActivation;
      if (!activation || activation.isActive) return fn();
      var events = ["pointerup", "touchend", "keyup"];
      var once = function () {
        events.forEach(function (t) {
          document.removeEventListener(t, once, true);
        });
        fn();
      };
      events.forEach(function (t) {
        document.addEventListener(t, once, true);
      });
    },
  },

  GamavasPass_Init: function (clientIdPtr, issuerPtr, analytics, test) {
    var clientId = UTF8ToString(clientIdPtr);
    var issuer = UTF8ToString(issuerPtr);
    function start() {
      GP.pass = window.GamavasPass.create({
        clientId: clientId,
        issuer: issuer,
        analytics: !!analytics,
        test: !!test,
        redirectUri: location.origin + location.pathname,
      });
      GP.pass.onChange(function (player) {
        GP.send("OnPlayerChanged", { player: player });
      });
      GP.pass.ready.then(function () {
        GP.send("OnReady", { player: GP.pass.user });
        var queued = GP.queue;
        GP.queue = [];
        queued.forEach(function (fn) {
          fn(GP.pass);
        });
      });
    }
    if (window.GamavasPass) return start();
    // Not in the page yet: load it. Adding it to the WebGL template's <head> is better, so the
    // sign-in popup can close before Unity loads.
    var script = document.createElement("script");
    script.src = issuer.replace(/\/api\/auth\/?$/, "") + "/sdk/pass.js";
    script.onload = start;
    script.onerror = function () {
      GP.send("OnReady", { error: "script" });
    };
    document.head.appendChild(script);
  },

  GamavasPass_SignIn: function (id, email) {
    GP.withPass(function (pass) {
      GP.onGesture(function () {
        GP.reply(id, pass.signIn({ email: !!email }));
      });
    });
  },

  GamavasPass_SignOut: function (id) {
    GP.withPass(function (pass) {
      GP.reply(id, pass.signOut());
    });
  },

  GamavasPass_Unlock: function (id, keyPtr, notify) {
    var key = UTF8ToString(keyPtr);
    GP.withPass(function (pass) {
      GP.reply(id, pass.unlock(key, { notify: !!notify }));
    });
  },

  GamavasPass_Achievements: function (id) {
    GP.withPass(function (pass) {
      GP.reply(id, pass.achievements());
    });
  },

  // Null when signed out. For the game's own server to verify (never needs a click).
  GamavasPass_AccessToken: function (id) {
    GP.withPass(function (pass) {
      GP.reply(id, pass.getAccessToken());
    });
  },

  GamavasPass_Owns: function (id) {
    GP.withPass(function (pass) {
      GP.reply(id, pass.owns());
    });
  },

  // The checkout is a popup too: same click rule as signing in.
  GamavasPass_Purchase: function (id) {
    GP.withPass(function (pass) {
      GP.onGesture(function () {
        GP.reply(id, pass.purchase());
      });
    });
  },

  GamavasPass_Items: function (id) {
    GP.withPass(function (pass) {
      GP.reply(id, pass.items());
    });
  },

  // Gamavas's item checkout is a popup: same click rule as signing in.
  GamavasPass_Buy: function (id, keyPtr, quantity) {
    var key = UTF8ToString(keyPtr);
    GP.withPass(function (pass) {
      GP.onGesture(function () {
        GP.reply(id, pass.buy(key, { quantity: quantity }));
      });
    });
  },

  GamavasPass_Consume: function (id, keyPtr, quantity) {
    var key = UTF8ToString(keyPtr);
    GP.withPass(function (pass) {
      GP.reply(id, pass.consume(key, quantity));
    });
  },

  GamavasPass_Progress: function (id) {
    GP.withPass(function (pass) {
      GP.reply(id, pass.progress());
    });
  },
};

autoAddDeps(GamavasPassLib, "$GP");
mergeInto(LibraryManager.library, GamavasPassLib);
