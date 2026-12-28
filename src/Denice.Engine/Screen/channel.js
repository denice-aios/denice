/* The screen's end of the typed, versioned core<->screen message channel (the core's end: Messages/ScreenChannel.cs).
 *
 * One WebSocket to the application server's endpoint, /platform/<endpoint>, with the run's token read from the same
 * server. Every message is one JSON envelope: { v, kind, id?, name?, body?, error? }.
 *   kind 'welcome'   the core's first envelope: { protocol, messages: [{ name, from, kind, retained, body, reply? }] },
 *                    each body and reply a JSON Schema exported from the core's C# contract.
 *   kind 'event'     one-way: name, body.
 *   kind 'request'   answered once: id, name, body; the answer is a 'response' (id, body) or an 'error' (id, error).
 *   kind 'error'     { code, message }: a refused request (its id), or an envelope that could not be handled (no id).
 * Every body, both ways, is checked against its message's schema: one the core sends before it is handed on, one the
 * screen sends before it goes out. Nothing is handled before the welcome; a welcome of another protocol ends the
 * connection. A closed connection fails the screen's waiting requests and connects again (250 ms, 500 ms, 1 s, 2 s, then
 * every 5 s), and the core sends its retained events again on the new connection.
 *
 * DeniceChannel.connect({ endpoint, onNote, onState }) -> channel
 *   onState(connected)                           hears each connection welcomed (true) and each welcomed one closing (false)
 *   channel.handle(name, async (body) => reply)  answers a request the core asks; throw { code, message } to refuse it
 *   channel.on(name, (body) => {})               hears an event the core sends
 *   channel.request(name, body) -> Promise       asks the core; rejects with { code, message }
 *   channel.emit(name, body)                     sends an event to the core
 */
(function () {
  'use strict';

  const PROTOCOL = 1;
  /** The error codes, the same on both sides (Messages/MessageFaults.cs). */
  const FAULTS = Object.freeze({
    badEnvelope: 'bad-envelope', unsupportedVersion: 'unsupported-version', unknownMessage: 'unknown-message',
    badBody: 'bad-body', refused: 'refused', unknownRequest: 'unknown-request', disconnected: 'disconnected',
  });
  /** The JSON Schema keywords this checker knows. A schema with any other keyword is refused when the welcome arrives, so
   *  no rule the core declares is ever silently left unchecked. Annotations (default, description, title) check nothing. */
  const KEYWORDS = ['type', 'properties', 'required', 'additionalProperties', 'items', 'enum', '$ref', 'default', 'description', 'title'];
  const RETRY = [250, 500, 1000, 2000, 5000];

  const fault = (code, message) => ({ code, message });
  const isObject = (v) => v !== null && typeof v === 'object' && !Array.isArray(v);
  const own = (o, k) => Object.prototype.hasOwnProperty.call(o, k);
  const TYPES = {
    object: isObject, array: Array.isArray, string: (v) => typeof v === 'string', boolean: (v) => typeof v === 'boolean',
    integer: Number.isInteger, number: (v) => typeof v === 'number' && Number.isFinite(v), null: (v) => v === null,
  };

  /** Throws unless every schema in the tree uses only KEYWORDS and every type is one this checker knows. */
  function assertKnown(schema, at) {
    if (typeof schema === 'boolean') return;
    if (!isObject(schema)) throw new Error(at + ': a schema is an object or a boolean');
    for (const k of Object.keys(schema)) if (!KEYWORDS.includes(k)) throw new Error(at + ': the screen does not check the keyword ' + k);
    for (const t of [].concat(schema.type || [])) if (!own(TYPES, t)) throw new Error(at + ': the screen does not check the type ' + t);
    for (const k of Object.keys(schema.properties || {})) assertKnown(schema.properties[k], at + '.' + k);
    if (schema.items !== undefined) assertKnown(schema.items, at + '[]');
    if (schema.additionalProperties !== undefined) assertKnown(schema.additionalProperties, at + '.*');
  }

  /** The value a JSON pointer ('#/properties/a') names in a root schema. */
  function resolve(root, ref) {
    if (ref === '#') return root;
    if (!ref.startsWith('#/')) throw new Error('the screen resolves only local references, not ' + ref);
    return ref.slice(2).split('/').map((p) => p.replace(/~1/g, '/').replace(/~0/g, '~')).reduce((s, p) => s[p], root);
  }

  /** The first way a value breaks a schema, in words, or null when it matches. */
  function check(schema, value, at, root) {
    if (schema === true) return null;
    if (schema === false) return at + ' is not allowed';
    if (schema.$ref) return check(resolve(root, schema.$ref), value, at, root);
    const types = [].concat(schema.type || []);
    if (types.length && !types.some((t) => TYPES[t](value))) return at + ' must be ' + types.join(' or ');
    if (schema.enum && !schema.enum.includes(value)) return at + ' must be one of ' + schema.enum.map(String).join(', ');
    if (isObject(value)) {
      for (const k of schema.required || []) if (!own(value, k)) return at + '.' + k + ' is missing';
      for (const k of Object.keys(value)) {
        const sub = schema.properties && own(schema.properties, k) ? schema.properties[k] : schema.additionalProperties;
        const broken = sub === undefined ? null : check(sub, value[k], at + '.' + k, root);
        if (broken) return broken;
      }
    }
    if (Array.isArray(value) && schema.items !== undefined) {
      for (let i = 0; i < value.length; i++) {
        const broken = check(schema.items, value[i], at + '[' + i + ']', root);
        if (broken) return broken;
      }
    }
    return null;
  }

  /** The envelope carries exactly the fields its kind needs (Messages/Envelope.cs, IsWellFormed). */
  function wellFormed(e) {
    const has = (k) => e[k] !== undefined && e[k] !== null;
    const only = (...ks) => Object.keys(e).every((k) => k === 'v' || k === 'kind' || ks.includes(k));
    switch (e.kind) {
      case 'welcome': return only('body') && isObject(e.body);
      case 'event': return only('name', 'body') && typeof e.name === 'string' && isObject(e.body);
      case 'request': return only('id', 'name', 'body') && Number.isInteger(e.id) && typeof e.name === 'string' && isObject(e.body);
      case 'response': return only('id', 'body') && Number.isInteger(e.id) && isObject(e.body);
      case 'error': return only('id', 'error') && (!has('id') || Number.isInteger(e.id)) && isObject(e.error)
        && typeof e.error.code === 'string' && typeof e.error.message === 'string';
      default: return false;
    }
  }

  /** The catalogue the welcome carries, each message by name, every schema known to this checker. */
  function readCatalogue(body) {
    if (body.protocol !== PROTOCOL || !Array.isArray(body.messages)) throw new Error('the core speaks protocol ' + body.protocol + '; this page speaks ' + PROTOCOL);
    const byName = new Map();
    for (const m of body.messages) {
      assertKnown(m.body, m.name + ' body');
      if (m.reply !== undefined) assertKnown(m.reply, m.name + ' reply');
      byName.set(m.name, m);
    }
    return byName;
  }

  function connect(options) {
    const endpoint = options.endpoint;
    const note = options.onNote || (() => {});
    const state = options.onState || (() => {});
    const handlers = new Map(), listeners = new Map(), waiting = new Map();
    let socket = null, catalogue = null, nextId = 0, attempt = 0;

    /** The message of a name from a side as a kind, or null. */
    const find = (name, from, kind) => {
      const m = catalogue && catalogue.get(name);
      return m && m.from === from && m.kind === kind ? m : null;
    };
    /** Sends on the connection an envelope belongs to; one that has closed since takes nothing more. */
    const send = (s, envelope) => { if (s.readyState === WebSocket.OPEN) s.send(JSON.stringify(Object.assign({ v: PROTOCOL }, envelope))); };
    const refuse = (s, id, code, message) => {
      note('screen channel: refused (' + code + '): ' + message);
      send(s, id === undefined || id === null ? { kind: 'error', error: fault(code, message) } : { kind: 'error', id, error: fault(code, message) });
    };
    const reason = (err) => [err && err.code ? err.code : FAULTS.refused, err && err.message ? err.message : String(err)];
    /** Throws a bad-body fault unless the body matches its schema. */
    const checked = (schema, body, what) => {
      const broken = check(schema, body, what, schema);
      if (broken) throw fault(FAULTS.badBody, broken);
      return body;
    };

    async function answer(s, e) {
      const m = find(e.name, 'core', 'request');
      const handler = m && handlers.get(e.name);
      if (!handler) { refuse(s, e.id, FAULTS.unknownMessage, 'the screen does not answer ' + e.name); return; }
      try {
        const reply = await handler(checked(m.body, e.body, e.name));
        send(s, { kind: 'response', id: e.id, body: checked(m.reply, reply === undefined ? {} : reply, e.name + ' reply') });
      } catch (err) {
        refuse(s, e.id, ...reason(err));
      }
    }

    function hear(s, e) {
      const m = find(e.name, 'core', 'event');
      const listener = m && listeners.get(e.name);
      if (!listener) { refuse(s, null, FAULTS.unknownMessage, 'the screen does not hear ' + e.name); return; }
      try { listener(checked(m.body, e.body, e.name)); } catch (err) { refuse(s, null, ...reason(err)); }
    }

    function settle(s, e) {
      const w = waiting.get(e.id);
      if (!w) {
        if (e.kind === 'error') note('screen channel: the core reported ' + e.error.code + ': ' + e.error.message);
        else refuse(s, null, FAULTS.unknownRequest, 'the core answered request ' + e.id + ', which is not waiting');
        return;
      }
      waiting.delete(e.id);
      if (e.kind === 'error') { w.reject(e.error); return; }
      try { w.resolve(checked(w.reply, e.body, w.name + ' reply')); } catch (err) { w.reject(err); }
    }

    function receive(s, text) {
      let e;
      try { e = JSON.parse(text); } catch (err) { refuse(s, null, FAULTS.badEnvelope, 'the core sent text that is not JSON'); return; }
      if (!isObject(e)) { refuse(s, null, FAULTS.badEnvelope, 'the core sent JSON that is not an envelope'); return; }
      if (e.v !== PROTOCOL) { refuse(s, e.kind === 'request' ? e.id : null, FAULTS.unsupportedVersion, 'the core speaks protocol ' + e.v + '; this page speaks ' + PROTOCOL); return; }
      if (!wellFormed(e)) { refuse(s, e.kind === 'request' && Number.isInteger(e.id) ? e.id : null, FAULTS.badEnvelope, 'the core sent a ' + e.kind + ' envelope without exactly the fields it needs'); return; }
      if (e.kind === 'welcome') {
        try { catalogue = readCatalogue(e.body); attempt = 0; } catch (err) { note('screen channel: ' + err.message); s.close(1002, 'protocol'); return; }
        state(true);
        return;
      }
      if (!catalogue) { refuse(s, e.kind === 'request' ? e.id : null, FAULTS.badEnvelope, 'the core sent a ' + e.kind + ' before its welcome'); return; }
      if (e.kind === 'event') hear(s, e);
      else if (e.kind === 'request') answer(s, e);
      else settle(s, e);
    }

    function closed() {
      if (catalogue) state(false);
      catalogue = null; socket = null;
      for (const w of waiting.values()) w.reject(fault(FAULTS.disconnected, 'the core disconnected before it answered'));
      waiting.clear();
      setTimeout(open, RETRY[Math.min(attempt++, RETRY.length - 1)]);
    }

    async function open() {
      let token;
      try {
        const r = await fetch('/platform/' + endpoint + '/token', { cache: 'no-store' });
        if (!r.ok) throw new Error('the token route answered ' + r.status);
        token = await r.text();
      } catch (err) {
        note('screen channel: no token yet (' + err.message + ')');
        closed();
        return;
      }
      const url = new URL('/platform/' + endpoint, location.href);
      url.protocol = url.protocol === 'https:' ? 'wss:' : 'ws:';
      url.searchParams.set('token', token);
      const s = new WebSocket(url);
      socket = s;
      s.addEventListener('message', (m) => { if (socket === s) receive(s, m.data); });
      s.addEventListener('close', () => { if (socket === s) closed(); });
    }

    const register = (map, name, fn) => {
      if (map.has(name)) throw new Error(name + ' already has its one handler');
      map.set(name, fn);
    };
    const channel = {
      handle(name, fn) { register(handlers, name, fn); return channel; },
      on(name, fn) { register(listeners, name, fn); return channel; },
      request(name, body) {
        const m = find(name, 'screen', 'request');
        if (!m) return Promise.reject(fault(catalogue ? FAULTS.unknownMessage : FAULTS.disconnected, 'the screen cannot ask ' + name + ' now'));
        try { checked(m.body, body, name); } catch (err) { return Promise.reject(err); }
        const id = ++nextId;
        return new Promise((resolve, reject) => {
          waiting.set(id, { name, reply: m.reply, resolve, reject });
          send(socket, { kind: 'request', id, name, body });
        });
      },
      emit(name, body) {
        const m = find(name, 'screen', 'event');
        if (!m) throw fault(catalogue ? FAULTS.unknownMessage : FAULTS.disconnected, 'the screen cannot send ' + name + ' now');
        send(socket, { kind: 'event', name, body: checked(m.body, body, name) });
      },
    };
    open();
    return channel;
  }

  window.DeniceChannel = { PROTOCOL, FAULTS, KEYWORDS, check, connect };
})();
