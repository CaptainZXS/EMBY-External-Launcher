/* Code-level tests for Media Remote's Emby library browsing feature.
 * Run: node tests/RemoteLibraryTests/remote_library.test.js
 * Zero external dependencies; exercises the real library.js module plus the
 * Android WebView assets/native bridge structure. */
'use strict';

const assert = require('assert');
const fs = require('fs');
const path = require('path');
const lib = require('../../android/app/src/main/assets/www/library.js');

let passed = 0;
const failures = [];
function test(name, fn) {
    try {
        const result = fn();
        if (result && typeof result.then === 'function') {
            return result.then(() => { passed++; console.log('PASS  ' + name); },
                (error) => { failures.push(name + ': ' + (error && error.stack || error)); console.log('FAIL  ' + name + ' — ' + (error && error.message || error)); });
        }
        passed++;
        console.log('PASS  ' + name);
    } catch (error) {
        failures.push(name + ': ' + (error && error.stack || error));
        console.log('FAIL  ' + name + ' — ' + (error && error.message || error));
    }
    return Promise.resolve();
}
function approx(actual, expected, eps, message) {
    if (Math.abs(actual - expected) > (eps || 0.05)) {
        throw new Error((message || 'approx') + ': expected ' + expected + ' got ' + actual);
    }
}

const ROOT = path.resolve(__dirname, '..', '..');
const readAsset = (name) => fs.readFileSync(path.join(ROOT, 'android', 'app', 'src', 'main', 'assets', 'www', name), 'utf8');
const html = readAsset('index.html');
const appJs = readAsset('app.js');
const css = readAsset('styles.css');
const libraryJs = readAsset('library.js');
const mainActivity = fs.readFileSync(path.join(ROOT, 'android', 'app', 'src', 'main', 'java', 'com', 'mediaremote', 'app', 'MainActivity.kt'), 'utf8');
const sessionStore = fs.readFileSync(path.join(ROOT, 'android', 'app', 'src', 'main', 'java', 'com', 'mediaremote', 'app', 'EmbySessionStore.kt'), 'utf8');

function item(id, overrides) {
    return lib.normalizeItem(Object.assign({
        Id: id, Name: 'Item ' + id, Type: 'Movie', MediaType: 'Video',
        ProductionYear: 2024, RunTimeTicks: 36000000000,
        ImageTags: { Primary: 'tag-' + id }
    }, overrides || {}));
}

const tests = [];
function queue(name, fn) { tests.push([name, fn]); }

// ------------------------------------------------------------------ grid
queue('Grid metrics stay within 2x2, preserve aspect ratio and avoid horizontal overflow', () => {
    const sizes = lib.SIZE_ORDER;
    assert.ok(sizes.includes('large') && sizes.includes('extra-large'));
    for (const size of sizes) {
        for (const width of [288, 328, 400, 640, 900]) {
            for (const height of [300, 520, 720]) {
                const m = lib.computeGridMetrics(width, height, size, 2 / 3);
                assert.ok(m.columns >= 1 && m.columns <= 2, 'columns ' + m.columns);
                assert.ok(m.visibleRows >= 1 && m.visibleRows <= 2, 'rows ' + m.visibleRows);
                assert.ok(m.tileWidth * m.columns + m.gap * (m.columns - 1) <= width + 0.1, 'horizontal overflow');
                approx(m.artworkHeight, m.tileWidth / (2 / 3), 0.05, 'aspect ratio');
                assert.ok(m.gridMaxHeight <= height + 0.1, 'grid max height exceeds viewport');
                assert.ok(m.gridMaxHeight <= (m.visibleRows * m.rowHeight + (m.visibleRows - 1) * m.gap) + 0.1);
            }
        }
    }
    const large = lib.computeGridMetrics(328, 560, 'large', 16 / 9);
    const extra = lib.computeGridMetrics(328, 560, 'extra-large', 16 / 9);
    assert.strictEqual(large.columns, 2);
    assert.strictEqual(extra.columns, 1);
    assert.ok(extra.tileWidth > large.tileWidth, 'extra large artwork must be larger');
    approx(large.artworkHeight, large.tileWidth / (16 / 9), 0.05);
    assert.strictEqual(lib.normalizeSize('EXTRA_LARGE'), 'extra-large');
    assert.strictEqual(lib.normalizeSize('bogus'), lib.DEFAULT_SIZE);
    assert.strictEqual(lib.MAX_COLUMNS, 2);
    assert.strictEqual(lib.MAX_VISIBLE_ROWS, 2);
});

// ------------------------------------------------------------- artwork
queue('Artwork candidates use real Emby tags and proxy URLs hide the token', () => {
    const rich = lib.normalizeItem({
        Id: 'movie-1', Name: 'Movie', Type: 'Movie', MediaType: 'Video',
        ImageTags: { Primary: 'primary-tag', Thumb: 'thumb-tag' },
        BackdropImageTags: ['backdrop-tag'],
        ParentBackdropItemId: 'parent-1', ParentBackdropImageTag: 'parent-tag',
        PrimaryImageAspectRatio: 0.68
    });
    const candidates = lib.getArtworkCandidates(rich);
    assert.deepStrictEqual(candidates.map(c => c.type), ['Primary', 'Thumb', 'Backdrop', 'Backdrop']);
    assert.strictEqual(candidates[0].tag, 'primary-tag');
    assert.strictEqual(candidates[3].itemId, 'parent-1');
    const url = lib.buildImageProxyUrl(rich.id, candidates[0], 380);
    assert.ok(url.startsWith('/emby-image?'));
    assert.ok(url.includes('itemId=movie-1'));
    assert.ok(url.includes('type=Primary'));
    assert.ok(url.includes('tag=primary-tag'));
    assert.ok(url.includes('maxWidth=380'));
    assert.ok(!url.includes('api_key') && !url.includes('token') && !url.includes('http'), 'proxy URL must not expose token/server');
    const clamped = lib.buildImageProxyUrl('a b/c', { type: 'Thumb', tag: 't&x' }, 99999);
    assert.ok(clamped.includes('itemId=a%20b%2Fc'));
    assert.ok(clamped.includes('tag=t%26x'));
    assert.ok(clamped.includes('maxWidth=1600'));
    assert.deepStrictEqual(lib.getArtworkCandidates(lib.normalizeItem({ Id: 'x', Name: 'No Art', Type: 'Folder', IsFolder: true })), []);
});

queue('Artwork aspect ratios follow Emby metadata and media type', () => {
    assert.strictEqual(lib.getAspectRatio(item('ep', { Type: 'Episode', MediaType: 'Video', ImageTags: {} }), 'tvshows'), 16 / 9);
    approx(lib.getAspectRatio(item('mv', { ImageTags: {} }), 'movies'), 2 / 3, 0.001);
    assert.strictEqual(lib.getAspectRatio(item('au', { Type: 'Audio', MediaType: 'Audio', ImageTags: {} }), 'music'), 1);
    const explicit = item('ex', { PrimaryImageAspectRatio: 1.25 });
    assert.strictEqual(lib.getAspectRatio(explicit, 'movies'), 1.25);
});

// ------------------------------------------------------- items/navigation
queue('Emby query builder mirrors library hierarchy and pagination', () => {
    assert.ok(lib.buildLibrariesPath('u 1').startsWith('/Users/u%201/Views'));
    const moviesLib = { id: 'lib-movies', type: 'CollectionFolder', collectionType: 'movies' };
    const movies = lib.buildItemsPath({ userId: 'u1', parentId: 'lib-movies', container: moviesLib, isLibraryRoot: true, startIndex: 0, limit: 60 });
    assert.ok(movies.includes('IncludeItemTypes=Movie'));
    assert.ok(movies.includes('Recursive=true'));
    assert.ok(movies.includes('ParentId=lib-movies'));
    assert.ok(movies.includes('Limit=60'));
    assert.ok(movies.includes('StartIndex=0'));
    assert.ok(decodeURIComponent(movies).includes('PrimaryImageAspectRatio') &&
        decodeURIComponent(movies).includes('ImageTags') && decodeURIComponent(movies).includes('MediaSources'));
    const tv = lib.buildItemsPath({ userId: 'u1', parentId: 'lib-tv', container: { type: 'CollectionFolder', collectionType: 'tvshows' }, isLibraryRoot: true, startIndex: 0, limit: 60 });
    assert.ok(tv.includes('IncludeItemTypes=Series') && tv.includes('Recursive=true'));
    const series = lib.buildItemsPath({ userId: 'u1', parentId: 'series-1', container: { type: 'Series', collectionType: '' }, isLibraryRoot: false, startIndex: 0, limit: 60 });
    assert.ok(series.includes('IncludeItemTypes=Season') && series.includes('Recursive=false'));
    const season = lib.buildItemsPath({ userId: 'u1', parentId: 'season-1', container: { type: 'Season' }, isLibraryRoot: false, startIndex: 0, limit: 60 });
    assert.ok(season.includes('IncludeItemTypes=Episode') && season.includes('Recursive=false'));
    assert.ok(decodeURIComponent(season).includes('ParentIndexNumber,IndexNumber'));
    const artist = lib.buildItemsPath({ userId: 'u1', parentId: 'a1', container: { type: 'MusicArtist' }, isLibraryRoot: false, startIndex: 0, limit: 60 });
    assert.ok(artist.includes('IncludeItemTypes=MusicAlbum'));
    const album = lib.buildItemsPath({ userId: 'u1', parentId: 'al1', container: { type: 'MusicAlbum' }, isLibraryRoot: false, startIndex: 0, limit: 60 });
    assert.ok(album.includes('IncludeItemTypes=Audio'));
    const mixed = lib.buildItemsPath({ userId: 'u1', parentId: 'folder-1', container: { type: 'Folder', collectionType: '' }, isLibraryRoot: false, startIndex: 120, limit: 60 });
    assert.ok(!mixed.includes('IncludeItemTypes') && mixed.includes('Recursive=false') && mixed.includes('StartIndex=120'));
    assert.strictEqual(lib.getDefaultChildType({ collectionType: 'movies' }), 'Movie');
    assert.strictEqual(lib.getDefaultChildType({ collectionType: 'tvshows' }), 'Series');
    assert.strictEqual(lib.getDefaultChildType({ collectionType: 'music' }), 'MusicArtist');
});

queue('Item normalization classifies folders, episodes, audio and playable items', () => {
    const episode = item('ep1', { Type: 'Episode', MediaType: 'Video', ParentIndexNumber: 1, IndexNumber: 2, SeriesName: 'Show', IsFolder: false });
    assert.strictEqual(episode.playable, true);
    assert.strictEqual(episode.isFolder, false);
    assert.ok(lib.itemMetaLine(episode).includes('S01E02') && lib.itemMetaLine(episode).includes('Show'));
    const series = item('se1', { Type: 'Series', MediaType: '', IsFolder: true, ChildCount: 3 });
    assert.strictEqual(series.isFolder, true);
    assert.strictEqual(series.playable, false);
    const audio = item('au1', { Type: 'Audio', MediaType: 'Audio', IsFolder: false });
    assert.strictEqual(audio.isAudio, true);
    assert.strictEqual(audio.playable, true);
    const response = lib.normalizeItemsResponse({ Items: [{ Id: 'a', Name: 'A', Type: 'Movie' }, { Id: 'b', Name: 'B', Type: 'Folder', IsFolder: true }], TotalRecordCount: 2 });
    assert.strictEqual(response.items.length, 2);
    assert.strictEqual(response.total, 2);
});

// ------------------------------------------------------ session manager
function createFakeNative(initial) {
    const fake = {
        info: initial || { hasSession: false },
        storedSession: null,
        cleared: 0,
        savedCount: 0,
        requests: [],
        handler: null,
        loadInfo() { return this.info; },
        save(session) {
            this.savedCount++;
            this.storedSession = Object.assign({}, session);
            this.info = { hasSession: true, saved: true, serverUrl: session.serverUrl, userId: session.userId, userName: session.userName, serverId: session.serverId };
            return { hasSession: true, saved: true };
        },
        clear() { this.cleared++; this.info = { hasSession: false }; this.storedSession = null; },
        request(method, path, body) {
            this.requests.push({ method, path, body });
            if (this.handler) return Promise.resolve(this.handler(method, path, body));
            return Promise.resolve({ status: 200, body: '', error: '' });
        }
    };
    return fake;
}

queue('Session manager signs in via existing credentials, saves token securely and restores after restart', async () => {
    const native = createFakeNative();
    native.handler = (method, path) => path === '/Users/u1'
        ? { status: 200, body: JSON.stringify({ Id: 'u1', Name: 'Alice', ServerId: 'srv1' }), error: '' }
        : { status: 404, body: '', error: '' };
    const changes = [];
    const session = lib.createEmbySessionManager({ native, onChange: (s) => changes.push(s) });
    const result = await session.signInFromReceiver({
        serverUrl: 'http://192.168.1.20:8096/', accessToken: 'emby-secret-token',
        userId: 'u1', userName: 'Alice', serverId: 'srv1'
    });
    assert.strictEqual(result.ok, true);
    assert.strictEqual(session.status(), 'active');
    assert.strictEqual(native.savedCount, 1);
    assert.strictEqual(native.storedSession.accessToken, 'emby-secret-token');
    assert.strictEqual(native.storedSession.serverUrl, 'http://192.168.1.20:8096');
    assert.strictEqual(native.requests[0].path, '/Users/u1');
    const snap = session.getSnapshot();
    assert.strictEqual(snap.session.userName, 'Alice');
    assert.strictEqual(snap.session.serverId, 'srv1');
    assert.ok(JSON.stringify(snap).indexOf('emby-secret-token') === -1, 'token must not be exposed in JS session snapshot');
    assert.strictEqual(changes.length > 0, true);

    // Simulate app restart: a new manager restores from the native secure store.
    const restored = lib.createEmbySessionManager({ native, onChange: () => {} });
    await restored.restore();
    assert.strictEqual(restored.status(), 'active');
    assert.strictEqual(native.savedCount, 1, 'restore must not ask for credentials or overwrite the saved session');
    assert.strictEqual(native.requests[native.requests.length - 1].path, '/Users/u1');
});

queue('Session manager handles expired token, offline server, recovery and user/server mismatch', async () => {
    const native = createFakeNative();
    let mode = 'ok';
    native.handler = (method, path) => {
        if (mode === 'expired') return { status: 401, body: '', error: '' };
        if (mode === 'offline') return { status: 0, body: '', error: 'NETWORK_ERROR' };
        if (mode === 'wrong-user') return { status: 200, body: JSON.stringify({ Id: 'other-user', Name: 'Mallory' }), error: '' };
        if (mode === 'wrong-server') return { status: 200, body: JSON.stringify({ Id: 'u1', Name: 'Alice', ServerId: 'other-server' }), error: '' };
        return { status: 200, body: JSON.stringify({ Id: 'u1', Name: 'Alice', ServerId: 'srv1' }), error: '' };
    };
    const session = lib.createEmbySessionManager({ native });
    await session.signInFromReceiver({ serverUrl: 'http://host:8096', accessToken: 'tok', userId: 'u1', userName: 'Alice', serverId: 'srv1' });
    assert.strictEqual(session.status(), 'active');

    mode = 'offline';
    await session.retry();
    assert.strictEqual(session.status(), 'offline');
    assert.strictEqual(session.getSnapshot().code, 'EMBY_UNAVAILABLE');
    assert.ok(session.getSnapshot().session && session.getSnapshot().session.userId === 'u1', 'metadata kept while offline');

    mode = 'ok';
    await session.retry();
    assert.strictEqual(session.status(), 'active');

    mode = 'expired';
    await session.retry();
    assert.strictEqual(session.status(), 'expired');
    assert.strictEqual(session.getSnapshot().code, 'AUTH_EXPIRED');
    assert.ok(native.cleared >= 1, 'expired token cleared from secure store');

    // Re-sign-in then verify mismatches clear the session.
    mode = 'ok';
    await session.signInFromReceiver({ serverUrl: 'http://host:8096', accessToken: 'tok2', userId: 'u1', userName: 'Alice', serverId: 'srv1' });
    mode = 'wrong-user';
    await session.retry();
    assert.strictEqual(session.status(), 'invalid');
    assert.strictEqual(session.getSnapshot().session, null);

    mode = 'ok';
    await session.signInFromReceiver({ serverUrl: 'http://host:8096', accessToken: 'tok3', userId: 'u1', userName: 'Alice', serverId: 'srv1' });
    mode = 'wrong-server';
    await session.retry();
    assert.strictEqual(session.status(), 'invalid');
    assert.strictEqual(session.getSnapshot().code, 'SERVER_MISMATCH');

    mode = 'ok';
    await session.signInFromReceiver({ serverUrl: 'http://host:8096', accessToken: 'tok4', userId: 'u1', userName: 'Alice', serverId: 'srv1' });
    await session.signOut();
    assert.strictEqual(session.status(), 'signed-out');
    assert.strictEqual(native.info.hasSession, false);
    const bad = await session.signInFromReceiver({ serverUrl: 'ftp://bad', accessToken: '', userId: '' });
    assert.strictEqual(bad.ok, false);
});

queue('Session requestJson handles 401 expiry and network errors', async () => {
    const native = createFakeNative();
    let status = 200;
    native.handler = () => status === 200
        ? { status: 200, body: JSON.stringify({ Items: [] }), error: '' }
        : status === 401
            ? { status: 401, body: '', error: '' }
            : { status: 0, body: '', error: 'TIMEOUT' };
    const session = lib.createEmbySessionManager({ native });
    await session.signInFromReceiver({ serverUrl: 'http://host:8096', accessToken: 't', userId: 'u1', userName: 'Alice', serverId: 's1' });
    const ok = await session.requestJson('GET', '/Users/u1/Views');
    assert.ok(ok && Array.isArray(ok.Items));
    status = 0;
    let netCode = '';
    try { await session.requestJson('GET', '/Users/u1/Views'); } catch (e) { netCode = e.code; }
    assert.strictEqual(netCode, 'EMBY_UNAVAILABLE');
    status = 401;
    let authCode = '';
    try { await session.requestJson('GET', '/Users/u1/Views'); } catch (e) { authCode = e.code; }
    assert.strictEqual(authCode, 'AUTH_EXPIRED');
    assert.strictEqual(session.status(), 'expired');
});

// ---------------------------------------------------- library controller
function createLibraryHarness() {
    const native = createFakeNative();
    const itemList = [];
    for (let i = 1; i <= 125; i++) {
        itemList.push({ Id: 'movie-' + i, Name: 'Movie ' + i, Type: 'Movie', MediaType: 'Video', ProductionYear: 2000 + (i % 20), ImageTags: { Primary: 'pt-' + i } });
    }
    const librariesResponse = {
        Items: [
            { Id: 'lib-movies', Name: 'Movies', Type: 'CollectionFolder', CollectionType: 'movies', ChildCount: 125 },
            { Id: 'lib-tv', Name: 'TV Shows', Type: 'CollectionFolder', CollectionType: 'tvshows', ChildCount: 2 },
            { Id: 'lib-music', Name: 'Music', Type: 'CollectionFolder', CollectionType: 'music', ChildCount: 0 }
        ],
        TotalRecordCount: 3
    };
    const requests = [];
    let failNextMovies = false;
    let slowNextMovies = null;
    native.handler = (method, url) => {
        requests.push({ method, url });
        const [pathPart, queryPart] = url.split('?');
        const params = new URLSearchParams(queryPart || '');
        if (pathPart === '/Users/u1') return { status: 200, body: JSON.stringify({ Id: 'u1', Name: 'Alice', ServerId: 'srv1' }), error: '' };
        if (pathPart === '/Users/u1/Views') return { status: 200, body: JSON.stringify(librariesResponse), error: '' };
        if (pathPart === '/Users/u1/Items') {
            const parent = params.get('ParentId');
            if (parent === 'lib-movies') {
                if (failNextMovies) { failNextMovies = false; return { status: 503, body: '', error: '' }; }
                if (slowNextMovies) {
                    const payload = slowNextMovies;
                    slowNextMovies = null;
                    return new Promise(resolve => setTimeout(() => resolve(payload), 20));
                }
                const start = Number(params.get('StartIndex') || 0);
                const limit = Number(params.get('Limit') || 60);
                const slice = itemList.slice(start, start + limit);
                return { status: 200, body: JSON.stringify({ Items: slice, TotalRecordCount: itemList.length }), error: '' };
            }
            if (parent === 'lib-tv') {
                return { status: 200, body: JSON.stringify({ Items: [{ Id: 'series-1', Name: 'Stub Show', Type: 'Series', IsFolder: true, ChildCount: 1 }], TotalRecordCount: 1 }), error: '' };
            }
            if (parent === 'series-1') {
                return { status: 200, body: JSON.stringify({ Items: [{ Id: 'season-1', Name: 'Season 1', Type: 'Season', IsFolder: true, IndexNumber: 1 }], TotalRecordCount: 1 }), error: '' };
            }
            if (parent === 'season-1') {
                return { status: 200, body: JSON.stringify({ Items: [{ Id: 'episode-1', Name: 'Pilot', Type: 'Episode', MediaType: 'Video', ParentIndexNumber: 1, IndexNumber: 1, SeriesName: 'Stub Show' }], TotalRecordCount: 1 }), error: '' };
            }
            if (parent === 'folder-empty') {
                return { status: 200, body: JSON.stringify({ Items: [], TotalRecordCount: 0 }), error: '' };
            }
            if (parent === 'lib-music') {
                return { status: 200, body: JSON.stringify({ Items: [], TotalRecordCount: 0 }), error: '' };
            }
        }
        return { status: 404, body: '{}', error: '' };
    };
    const session = lib.createEmbySessionManager({ native });
    const controller = lib.createLibraryController({ session, size: 'large' });
    return {
        native, session, controller, requests, itemList,
        setFailMovies() { failNextMovies = true; },
        setSlowMoviesResponse(payload) { slowNextMovies = payload; }
    };
}

queue('Library retrieval, switching, pagination and nested folder navigation', async () => {
    const h = createLibraryHarness();
    await h.session.signInFromReceiver({ serverUrl: 'http://pc-emby:8096', accessToken: 'tok', userId: 'u1', userName: 'Alice', serverId: 'srv1' });
    await h.controller.open();
    let state = h.controller.getState();
    assert.strictEqual(state.view, 'libraries');
    assert.strictEqual(state.loading, false);
    assert.deepStrictEqual(state.libraries.map(l => l.name), ['Movies', 'TV Shows', 'Music']);
    assert.ok(h.requests.some(r => r.url.startsWith('/Users/u1/Views')));

    await h.controller.selectLibrary('lib-movies');
    state = h.controller.getState();
    assert.strictEqual(state.view, 'browse');
    assert.strictEqual(state.selectedLibrary.id, 'lib-movies');
    assert.strictEqual(state.path.length, 1);
    assert.strictEqual(state.path[0].isLibraryRoot, true);
    assert.strictEqual(state.items.length, 60);
    assert.strictEqual(state.total, 125);
    assert.strictEqual(state.hasMore, true);
    const firstReq = h.requests.filter(r => r.url.includes('/Items?')).pop().url;
    assert.ok(firstReq.includes('IncludeItemTypes=Movie') && firstReq.includes('Recursive=true') && firstReq.includes('StartIndex=0'));

    await h.controller.loadMore();
    state = h.controller.getState();
    assert.strictEqual(state.items.length, 120);
    assert.strictEqual(state.hasMore, true);
    assert.strictEqual(state.loadingMore, false);
    await h.controller.loadMore();
    state = h.controller.getState();
    assert.strictEqual(state.items.length, 125);
    assert.strictEqual(state.hasMore, false);
    assert.ok(h.requests.filter(r => r.url.includes('/Items?')).some(r => r.url.includes('StartIndex=120')));

    // Switch to TV Shows: resets path and collection.
    await h.controller.selectLibrary('lib-tv');
    state = h.controller.getState();
    assert.strictEqual(state.selectedLibrary.id, 'lib-tv');
    assert.strictEqual(state.path.length, 1);
    assert.strictEqual(state.items.length, 1);
    assert.strictEqual(state.items[0].isFolder, true);
    assert.strictEqual(state.items[0].name, 'Stub Show');

    // Series -> Season -> Episode navigation uses nested non-recursive queries.
    const seriesOpen = await h.controller.openItem(state.items[0]);
    assert.strictEqual(seriesOpen.action, 'navigate');
    state = h.controller.getState();
    assert.strictEqual(state.path.length, 2);
    assert.strictEqual(state.items[0].type, 'Season');
    assert.ok(h.requests.filter(r => r.url.includes('/Items?')).pop().url.includes('IncludeItemTypes=Season'));
    await h.controller.openItem(state.items[0]);
    state = h.controller.getState();
    assert.strictEqual(state.path.length, 3);
    assert.strictEqual(state.items[0].type, 'Episode');
    assert.ok(h.requests.filter(r => r.url.includes('/Items?')).pop().url.includes('IncludeItemTypes=Episode'));
    const episodeOpen = await h.controller.openItem(state.items[0]);
    assert.strictEqual(episodeOpen.action, 'play');
    assert.strictEqual(episodeOpen.item.name, 'Pilot');
    assert.deepStrictEqual(episodeOpen.queueItemIds, ['episode-1']);

    // Back navigation pops folders, then library root, then exits to remote.
    assert.strictEqual(await h.controller.goBack(), 'browsed');
    assert.strictEqual(h.controller.getState().path.length, 2);
    assert.strictEqual(await h.controller.goBack(), 'browsed');
    assert.strictEqual(h.controller.getState().path.length, 1);
    assert.strictEqual(await h.controller.goBack(), 'libraries');
    assert.strictEqual(h.controller.getState().view, 'libraries');
    assert.strictEqual(await h.controller.goBack(), 'exit');

    // Switching via library list / chips resets nested path.
    await h.controller.selectLibrary('lib-tv');
    await h.controller.openItem(h.controller.getState().items[0]);
    await h.controller.selectLibrary('lib-music');
    state = h.controller.getState();
    assert.strictEqual(state.path.length, 1);
    assert.strictEqual(state.items.length, 0);
    assert.strictEqual(state.total, 0);
    assert.strictEqual(state.hasMore, false);

    // Queue context for playback includes neighbours around the selected item.
    const movieQueue = lib.buildQueueIds(h.itemList.map(i => ({ id: i.Id })), 2, 1);
    assert.deepStrictEqual(movieQueue, ['movie-2', 'movie-3', 'movie-4']);
});

queue('Library errors, retry, stale cancellation and expired session handling', async () => {
    const h = createLibraryHarness();
    await h.session.signInFromReceiver({ serverUrl: 'http://pc-emby:8096', accessToken: 'tok', userId: 'u1', userName: 'Alice', serverId: 'srv1' });
    await h.controller.open();
    h.setFailMovies();
    await h.controller.selectLibrary('lib-movies');
    let state = h.controller.getState();
    assert.ok(state.error && state.error.code === 'HTTP_503');
    assert.strictEqual(state.loading, false);
    assert.strictEqual(state.items.length, 0);
    await h.controller.retry();
    state = h.controller.getState();
    assert.strictEqual(state.error, null);
    assert.strictEqual(state.items.length, 60);

    // Stale response: slow Movies load is superseded by selecting TV Shows.
    h.setSlowMoviesResponse({ status: 200, body: JSON.stringify({ Items: h.itemList.slice(0, 1), TotalRecordCount: 1 }), error: '' });
    const slow = h.controller.selectLibrary('lib-movies');
    const quick = h.controller.selectLibrary('lib-tv');
    await Promise.all([slow, quick]);
    state = h.controller.getState();
    assert.strictEqual(state.selectedLibrary.id, 'lib-tv');
    assert.strictEqual(state.items[0].id, 'series-1', 'stale Movies response must be ignored');

    // Expired Emby token during navigation marks expired session, clears loading.
    h.native.handler = () => ({ status: 401, body: '', error: '' });
    await h.controller.forceRefresh();
    await new Promise(resolve => setTimeout(resolve, 5));
    assert.strictEqual(h.session.status(), 'expired');
    state = h.controller.getState();
    assert.strictEqual(state.loading, false);
    assert.strictEqual(state.loadingMore, false);
});

// ---------------------------------------------------- external player UI logic
queue('External player configuration normalizes PotPlayer defaults and blocks enabling when missing', () => {
    const config = lib.normalizePlayerConfiguration({
        enabled: false,
        preferredPlayer: 'PotPlayer',
        recommendedPlayer: 'PotPlayer',
        recommendedDownloadUrl: 'https://evil.example/',
        canEnable: false,
        message: 'PotPlayer is not installed',
        players: [
            { id: 'PotPlayer', name: 'PotPlayer', recommended: true, available: false, installed: false, selected: true, supportsInstanceReuse: true, executable: '', detectedExecutable: '', downloadUrl: 'https://potplayer.tv/' },
            { id: 'Vlc', name: 'VLC', available: true, installed: true, selected: false, supportsInstanceReuse: true,
              executable: 'C:\\Program Files\\VideoLAN\\VLC\\vlc.exe', downloadUrl: 'https://evil.example/' },
            { id: 'Custom', name: 'Custom player', available: false, installed: false, selected: false }
        ]
    });
    assert.strictEqual(config.recommendedPlayer, 'PotPlayer');
    assert.strictEqual(config.recommendedDownloadUrl, 'https://potplayer.tv/');
    assert.strictEqual(config.players[0].recommended, true);
    assert.strictEqual(config.players[0].downloadUrl, 'https://potplayer.tv/');
    assert.strictEqual(config.players[1].downloadUrl, '');
    const block = lib.enableBlockReason(config, 'PotPlayer', true);
    assert.ok(block.includes('PotPlayer') && block.includes('https://potplayer.tv/'));
    assert.strictEqual(lib.enableBlockReason(config, 'PotPlayer', false), '');
    assert.strictEqual(lib.enableBlockReason(config, 'Vlc', true), '');
    assert.ok(lib.enableBlockReason(config, 'Custom', true).includes('Custom'));

    const enabledConfig = lib.normalizePlayerConfiguration({
        enabled: true, preferredPlayer: 'Vlc',
        players: [{ id: 'Vlc', name: 'VLC', available: true, selected: true }]
    });
    assert.strictEqual(enabledConfig.enabled, true);
    assert.strictEqual(lib.findPlayer(enabledConfig, 'vlc').name, 'VLC');
    assert.strictEqual(lib.normalizePlayerConfiguration(null), null);
});

queue('Android WebView assets expose Select from Library, grid sizing, artwork proxy and external player UI', () => {
    assert.ok(html.includes('Select from Library'));
    assert.ok(html.includes('id="openLibraryBtn"'));
    assert.ok(html.includes('id="libraryView"'));
    assert.ok(html.includes('id="libraryGrid"'));
    assert.ok(html.includes('id="librarySizeControl"'));
    assert.ok(html.includes('data-size="large"') && html.includes('data-size="extra-large"'));
    assert.ok(html.includes('id="libraryBackBtn"') && html.includes('id="libraryCrumbs"'));
    assert.ok(html.includes('id="libraryState"') && html.includes('id="libraryStateRetryBtn"'));
    assert.ok(html.includes('id="playerSheet"') && html.includes('id="playerSaveBtn"') && html.includes('id="playerRefreshBtn"'));
    assert.ok(html.includes('<script src="library.js"'));
    assert.ok(appJs.includes('function openLibraryView') && appJs.includes('function playLibraryItem') &&
        appJs.includes("sendWsRequest('playItem'") && appJs.includes("sendWsRequest('playerSettings'") &&
        appJs.includes("sendWsRequest('setPlayerSettings'") && appJs.includes('function initializeLibrary') &&
        appJs.includes('function handleEmbyReadyPayload'));
    assert.ok(appJs.includes('embyRequest') && appJs.includes('getEmbySessionInfo') &&
        appJs.includes('saveEmbySession') && appJs.includes('openExternalUrl'));
    assert.ok(!appJs.includes('accessToken') || !/localStorage\.setItem\([^)]*accessToken/.test(appJs), 'access token must not be written to localStorage');
    assert.ok(css.includes('.library-grid') && css.includes('.media-art') && css.includes('.size-btn') &&
        css.includes('.library-entry') && css.includes('.library-state') && css.includes('backdrop-filter'));
    assert.ok(mainActivity.includes('fun saveEmbySession') && mainActivity.includes('fun getEmbySessionInfo') &&
        mainActivity.includes('fun embyRequest') && mainActivity.includes('fun clearEmbySession') &&
        mainActivity.includes('fun openExternalUrl') && mainActivity.includes('/emby-image') &&
        mainActivity.includes('X-Emby-Token') && mainActivity.includes('proxyEmbyImage'));
    assert.ok(sessionStore.includes('AndroidKeyStore') && sessionStore.includes('AES/GCM/NoPadding') &&
        sessionStore.includes('SharedPreferences') && sessionStore.includes('KEY_BLOB'));
    assert.ok(!/println\(.*(token|accessToken|password)/i.test(mainActivity + sessionStore), 'no token/password logging');
    assert.ok(!/console\.log\(.*(token|password)/i.test(appJs + libraryJs), 'no token/password console logging');
});

(async () => {
    for (const [name, fn] of tests) {
        await test(name, fn);
    }
    console.log('');
    console.log(`RESULT: ${passed} passed, ${failures.length} failed`);
    if (failures.length) {
        for (const failure of failures) console.log('---\n' + failure);
        process.exitCode = 1;
    }
})();
