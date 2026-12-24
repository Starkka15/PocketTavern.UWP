/**
 * uwp_bridge_shim.js
 *
 * Defines window.PtBridge on top of window.external.notify() so that pt_api.js
 * (kept byte-identical to the Android copy) works on the UWP WebView the same
 * way it does with Android's @JavascriptInterface bridge.
 *
 * C# -> JS: InvokeScriptAsync("eval", [code])
 * JS -> C#: window.external.notify(JSON.stringify({m, ...args})) -> WebView.ScriptNotify
 *
 * Android's bridge can answer synchronously. ScriptNotify cannot, so every
 * synchronous read (getContext, getMessageHeaders, varsGet, getCharacterAvatar,
 * getImageBackendCapabilities, getCharacterSetting) is served from a mirror
 * that lives in this page. JS-side writes update the mirror first and then
 * notify C#; C# pushes fresh values through the window.__ptUwp* entry points.
 *
 * Keep this file ES5: it runs on the EdgeHTML engine of Windows 10 Mobile.
 */
(function () {
    'use strict';

    function notify(obj) {
        try { window.external.notify(JSON.stringify(obj)); } catch (e) { /* ignore */ }
    }

    function str(v) { return (v === null || v === undefined) ? '' : String(v); }

    // ── Mirrors ───────────────────────────────────────────────────────────────

    var _contextJson = '{}';          // JSON string, as Android's getContext() returns
    var _imageCapsJson = '{}';        // JSON string
    var _headers = {};                // messageIndex -> [{text, extensionId, collapsibleText}]
    var _vars = {};                   // key -> JSON-encoded value
    var _avatar = '';                 // base64 PNG of the current character
    var _charSettingDefaults = {};    // key -> default value
    var _charSettingValues = {};      // key -> per-character value
    var _images = {};                 // token -> base64 of a recently generated image
    var _imageOrder = [];

    // Markers understood by JsExtensionHost: large payloads C# already has are
    // sent back as a short reference instead of the whole base64 string.
    var AVATAR_MARKER = '__PT_AVATAR__';
    var IMAGE_MARKER = '__PT_IMAGE__:';

    function compactImage(base64) {
        if (!base64 || typeof base64 !== 'string') return base64;
        if (_avatar && base64 === _avatar) return AVATAR_MARKER;
        for (var i = 0; i < _imageOrder.length; i++) {
            if (_images[_imageOrder[i]] === base64) return IMAGE_MARKER + _imageOrder[i];
        }
        return base64;
    }

    function compactOptions(optionsJson, fields) {
        try {
            var o = JSON.parse(optionsJson || '{}');
            var changed = false;
            for (var i = 0; i < fields.length; i++) {
                var v = o[fields[i]];
                var c = compactImage(v);
                if (c !== v) { o[fields[i]] = c; changed = true; }
            }
            return changed ? JSON.stringify(o) : (optionsJson || '{}');
        } catch (e) {
            return optionsJson || '{}';
        }
    }

    // ── Entry points called by C# ─────────────────────────────────────────────

    window.__ptUwpSetContext = function (json) { _contextJson = json || '{}'; };
    window.__ptUwpSetImageCaps = function (json) { _imageCapsJson = json || '{}'; };
    window.__ptUwpSetHeaders = function (map) { _headers = map || {}; };
    window.__ptUwpSetVars = function (map) { _vars = map || {}; };
    window.__ptUwpSetAvatar = function (base64) { _avatar = base64 || ''; };
    window.__ptUwpSetCharSettings = function (values) { _charSettingValues = values || {}; };
    window.__ptUwpRememberImage = function (token, base64) {
        if (!token || !base64) return;
        _images[token] = base64;
        _imageOrder.push(token);
        while (_imageOrder.length > 2) {
            var old = _imageOrder.shift();
            delete _images[old];
        }
    };

    /** Runs after pt_api.js: reports PT.eventSource.on() registrations for the dashboard. */
    window.__ptUwpPostInit = function () {
        if (!window.PT || !PT.eventSource || PT.eventSource.__ptUwpWrapped) return;
        var originalOn = PT.eventSource.on;
        PT.eventSource.on = function (eventName, callback) {
            var extId = window.__ptCurrentExtId || null;
            originalOn.call(PT.eventSource, eventName, callback);
            if (extId) notify({ m: 'reportHook', extId: extId, event: str(eventName) });
        };
        PT.eventSource.__ptUwpWrapped = true;
    };

    window.onerror = function (message, source, line) {
        notify({ m: 'log', msg: '[error] ' + str(message) + ' (line ' + str(line) + ')' });
        return true;
    };

    // ── Bridge ────────────────────────────────────────────────────────────────

    window.PtBridge = {

        // ── Prompt injection ─────────────────────────────────────────────────

        setPromptInjection: function (id, text, pos, dep) {
            notify({ m: 'setPromptInjection', id: str(id), text: str(text), pos: pos, dep: dep });
        },

        // ── Context ──────────────────────────────────────────────────────────

        getContext: function () { return _contextJson; },

        // ── Settings ─────────────────────────────────────────────────────────

        saveAllSettings: function (json) {
            notify({ m: 'saveAllSettings', json: str(json) });
        },

        // ── Logging ──────────────────────────────────────────────────────────

        log: function (msg) {
            notify({ m: 'log', msg: str(msg) });
        },

        // ── Quick reply buttons ──────────────────────────────────────────────

        registerButtons: function (id, json) {
            notify({ m: 'registerButtons', id: str(id), json: str(json) });
        },

        clearButtons: function (id) {
            notify({ m: 'clearButtons', id: str(id) });
        },

        // ── Send message ─────────────────────────────────────────────────────

        sendMessage: function (text) {
            notify({ m: 'sendMessage', text: str(text) });
        },

        // ── Message headers ──────────────────────────────────────────────────

        setMessageHeader: function (idx, text, extId, collapsible) {
            var key = String(idx);
            var id = str(extId);
            var list = (_headers[key] || []).filter(function (h) { return h.extensionId !== id; });
            if (str(text).trim()) {
                var entry = { text: str(text), extensionId: id };
                if (str(collapsible)) entry.collapsibleText = str(collapsible);
                list.push(entry);
            }
            if (list.length) _headers[key] = list; else delete _headers[key];
            notify({ m: 'setMessageHeader', idx: idx, text: str(text), extId: id, collapsible: str(collapsible) });
        },

        clearMessageHeader: function (idx) {
            delete _headers[String(idx)];
            notify({ m: 'clearMessageHeader', idx: idx });
        },

        clearAllHeaders: function () {
            _headers = {};
            notify({ m: 'clearAllHeaders' });
        },

        getMessageHeaders: function (idx) {
            var list = _headers[String(idx)];
            return list ? JSON.stringify(list) : '[]';
        },

        // ── Header buttons & menus ───────────────────────────────────────────

        registerHeaderButtons: function (id, json) {
            notify({ m: 'registerHeaderButtons', id: str(id), json: str(json) });
        },

        clearHeaderButtons: function (id) {
            notify({ m: 'clearHeaderButtons', id: str(id) });
        },

        registerHeaderMenu: function (id, json) {
            notify({ m: 'registerHeaderMenu', id: str(id), json: str(json) });
        },

        clearHeaderMenu: function (id) {
            notify({ m: 'clearHeaderMenu', id: str(id) });
        },

        // ── Message context actions ──────────────────────────────────────────

        registerMessageActions: function (id, json) {
            notify({ m: 'registerMessageActions', id: str(id), json: str(json) });
        },

        clearMessageActions: function (id) {
            notify({ m: 'clearMessageActions', id: str(id) });
        },

        // ── Output filters ───────────────────────────────────────────────────

        registerOutputFilter: function (id, pattern) {
            notify({ m: 'registerOutputFilter', id: str(id), pattern: str(pattern) });
        },

        clearOutputFilter: function (id) {
            notify({ m: 'clearOutputFilter', id: str(id) });
        },

        // ── Dialogs (async, resolved via __ptEditDialogResult) ───────────────

        showEditDialog: function (title, fieldsJson, cbId) {
            notify({ m: 'showEditDialog', title: str(title), fields: str(fieldsJson), cbId: str(cbId) });
        },

        // ── Hidden generation (async, resolved via __ptHiddenGenerateResult) ─

        generateHidden: function (prompt, cbId) {
            notify({ m: 'generateHidden', prompt: str(prompt), cbId: str(cbId) });
        },

        // ── Image generation (async, resolved via __ptImageGenerateResult) ───

        generateImage: function (prompt, optionsJson, cbId) {
            notify({
                m: 'generateImage', prompt: str(prompt),
                options: compactOptions(optionsJson, ['sourceImageBase64']), cbId: str(cbId)
            });
        },

        // ── Message insertion ────────────────────────────────────────────────

        insertMessage: function (content, optionsJson) {
            notify({
                m: 'insertMessage', content: str(content),
                options: compactOptions(optionsJson, ['imageBase64'])
            });
        },

        // ── Status row ───────────────────────────────────────────────────────

        setStatus: function (message) {
            notify({ m: 'setStatus', message: str(message) });
        },

        // ── Character settings ───────────────────────────────────────────────

        registerCharacterSettings: function (id, fieldsJson) {
            try {
                var fields = JSON.parse(fieldsJson || '[]');
                for (var i = 0; i < fields.length; i++) {
                    var key = fields[i].key || ('field' + i);
                    _charSettingDefaults[key] = str(fields[i]['default']);
                }
            } catch (e) { /* ignore */ }
            notify({ m: 'registerCharacterSettings', id: str(id), json: str(fieldsJson) });
        },

        getCharacterSetting: function (key) {
            if (_charSettingValues.hasOwnProperty(key)) return str(_charSettingValues[key]);
            if (_charSettingDefaults.hasOwnProperty(key)) return _charSettingDefaults[key];
            return '';
        },

        // ── Character images ─────────────────────────────────────────────────

        /** No face detector on this platform (Android's branch returns '' as well). */
        getCharacterFace: function () { return ''; },

        getCharacterAvatar: function () { return _avatar; },

        getImageBackendCapabilities: function () { return _imageCapsJson; },

        // ── Model list / selector (async) ────────────────────────────────────

        getAvailableModels: function (cbId) {
            notify({ m: 'getAvailableModels', cbId: str(cbId) });
        },

        setCurrentModel: function (modelName, cbId) {
            notify({ m: 'setCurrentModel', model: str(modelName), cbId: str(cbId) });
        },

        // ── Character import (async, resolved via __ptImportCharacterResult) ─

        importCharacterFromUrl: function (url, filename, cbId) {
            notify({ m: 'importCharacterFromUrl', url: str(url), filename: str(filename), cbId: str(cbId) });
        },

        importCharacterFromBase64: function (base64, filename, cbId) {
            notify({ m: 'importCharacterFromBase64', base64: str(base64), filename: str(filename), cbId: str(cbId) });
        },

        // ── Toast ────────────────────────────────────────────────────────────

        showToast: function (type, message) {
            notify({ m: 'showToast', type: str(type), message: str(message) });
        },

        // ── pt-variables ─────────────────────────────────────────────────────

        varsGet: function (key) {
            return _vars.hasOwnProperty(key) ? _vars[key] : 'null';
        },

        varsSet: function (key, valueJson) {
            _vars[key] = str(valueJson);
            notify({ m: 'varsSet', key: str(key), value: str(valueJson) });
        },

        varsDelete: function (key) {
            delete _vars[key];
            notify({ m: 'varsDelete', key: str(key) });
        },

        varsGetAll: function () {
            var parts = [];
            for (var k in _vars) {
                if (_vars.hasOwnProperty(k)) parts.push(JSON.stringify(k) + ':' + _vars[k]);
            }
            return '{' + parts.join(',') + '}';
        },

        varsClear: function () {
            _vars = {};
            notify({ m: 'varsClear' });
        },

        // ── Panels ───────────────────────────────────────────────────────────

        registerPanel: function (id, configJson) {
            notify({ m: 'registerPanel', id: str(id), json: str(configJson) });
        }
    };

    // Pre-initialize globals so reads never throw
    window.__ptDisabledExtensions = [];
    window.__ptCurrentExtId = null;
    window.__ptCurrentExtUrl = null;

})();
