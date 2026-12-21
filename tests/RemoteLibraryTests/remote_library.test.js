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
    assert.ok(url.includes('v=2'));
    assert.ok(!url.includes('api_key') && !url.includes('token') && !url.includes('http'), 'proxy URL must not expose token/server');
    const clamped = lib.buildImageProxyUrl('a b/c', { type: 'Thumb', tag: 't&x' }, 99999);
    assert.ok(clamped.includes('itemId=a%20b%2Fc'));
    assert.ok(clamped.includes('tag=t%26x'));
    assert.ok(clamped.includes('maxWidth=1600'));
    assert.deepStrictEqual(lib.getArtworkCandidates(lib.normalizeItem({ Id: 'x', Name: 'No Art', Type: 'Folder', IsFolder: true })), []);
});

queue('Artwork fallbacks cover episodes, seasons, series, music and parent item IDs', () => {
    // Query requests the real Emby image fallback fields.
    const query = decodeURIComponent(lib.buildItemsPath({
        userId: 'u1', parentId: 'lib-tv',
        container: { type: 'CollectionFolder', collectionType: 'tvshows' },
        isLibraryRoot: true, startIndex: 0, limit: 60
    }));
    for (const field of ['SeriesId', 'SeasonId', 'SeriesPrimaryImageTag', 'AlbumId',
        'AlbumPrimaryImageTag', 'PrimaryImageItemId', 'PrimaryImageTag',
        'ParentThumbItemId', 'ParentThumbImageTag', 'ParentBackdropItemId',
        'ParentBackdropImageTags']) {
        assert.ok(query.includes(field), 'missing artwork field ' + field);
    }

    // Episode without its own Primary uses its own Thumb, inherited primary,
    // parent thumb, own/parent backdrops, then the series poster.
    const episode = lib.normalizeItem({
        Id: 'ep-1', Name: 'Episode 1', Type: 'Episode', MediaType: 'Video',
        SeriesId: 'series-1', SeasonId: 'season-1',
        ImageTags: { Thumb: 'thumb-own' },
        PrimaryImageItemId: 'series-1', PrimaryImageTag: 'series-inherited',
        ParentThumbItemId: 'season-1', ParentThumbImageTag: 'season-thumb',
        SeriesPrimaryImageTag: 'series-primary',
        ParentBackdropItemId: 'series-1', ParentBackdropImageTags: ['series-backdrop'],
        BackdropImageTags: ['ep-backdrop']
    });
    let candidates = lib.getArtworkCandidates(episode);
    assert.deepStrictEqual(candidates.map(c => c.type + ':' + c.itemId + ':' + c.tag), [
        'Thumb:ep-1:thumb-own',
        'Primary:series-1:series-inherited',
        'Thumb:season-1:season-thumb',
        'Backdrop:ep-1:ep-backdrop',
        'Backdrop:series-1:series-backdrop'
    ]);
    // SeriesPrimaryImageTag still supplies the poster when no inherited
    // PrimaryImageTag is present.
    const seriesPosterOnly = lib.normalizeItem({
        Id: 'ep-3', Name: 'Episode 3', Type: 'Episode', MediaType: 'Video',
        SeriesId: 'series-3', SeriesPrimaryImageTag: 'series-3-poster'
    });
    assert.deepStrictEqual(lib.getArtworkCandidates(seriesPosterOnly).map(c => c.type + ':' + c.itemId + ':' + c.tag), [
        'Primary:series-3:series-3-poster'
    ]);
    // Parent/fallback candidates must address the parent item id in the proxy URL.
    const parentUrl = lib.buildImageProxyUrl('ep-1', candidates[4], 640);
    assert.ok(parentUrl.includes('itemId=series-1'), parentUrl);
    assert.ok(parentUrl.includes('type=Backdrop'));
    assert.ok(parentUrl.includes('tag=series-backdrop'));
    const ownFallbackUrl = lib.buildImageProxyUrl('ep-1', candidates[0], 320);
    assert.ok(ownFallbackUrl.includes('itemId=ep-1'));

    // Episode with only parent backdrop and series primary still has artwork.
    const sparseEpisode = lib.normalizeItem({
        Id: 'ep-2', Name: 'Episode 2', Type: 'Episode', MediaType: 'Video',
        SeriesId: 'series-2', SeriesPrimaryImageTag: 'series-2-poster',
        ParentBackdropItemId: 'series-2', ParentBackdropImageTags: ['series-2-backdrop']
    });
    candidates = lib.getArtworkCandidates(sparseEpisode);
    assert.deepStrictEqual(candidates.map(c => c.type + ':' + c.itemId + ':' + c.tag), [
        'Backdrop:series-2:series-2-backdrop',
        'Primary:series-2:series-2-poster'
    ]);

    // Season without its own image falls back to the series primary/backdrop.
    const season = lib.normalizeItem({
        Id: 'season-1', Name: 'Season 1', Type: 'Season', IsFolder: true,
        SeriesId: 'series-1', SeriesPrimaryImageTag: 'series-primary',
        ParentBackdropItemId: 'series-1', ParentBackdropImageTags: ['series-backdrop']
    });
    candidates = lib.getArtworkCandidates(season);
    assert.deepStrictEqual(candidates.map(c => c.type + ':' + c.itemId), [
        'Backdrop:series-1', 'Primary:series-1'
    ]);

    // Music track without its own image uses the album cover.
    const track = lib.normalizeItem({
        Id: 'track-1', Name: 'Track 1', Type: 'Audio', MediaType: 'Audio',
        AlbumId: 'album-1', AlbumPrimaryImageTag: 'album-cover', Album: 'Album'
    });
    candidates = lib.getArtworkCandidates(track);
    assert.deepStrictEqual(candidates.map(c => c.type + ':' + c.itemId + ':' + c.tag), [
        'Primary:album-1:album-cover'
    ]);
    const trackUrl = lib.buildImageProxyUrl('track-1', candidates[0], 320);
    assert.ok(trackUrl.includes('itemId=album-1') && trackUrl.includes('tag=album-cover'));

    // Album itself prefers its own primary tag.
    const album = lib.normalizeItem({
        Id: 'album-1', Name: 'Album', Type: 'MusicAlbum', IsFolder: true,
        ImageTags: { Primary: 'album-own' }, AlbumPrimaryImageTag: 'album-cover'
    });
    assert.deepStrictEqual(lib.getArtworkCandidates(album).map(c => c.itemId + ':' + c.tag),
        ['album-1:album-own']);

    // Legacy/singular parent backdrop field remains supported.
    const legacy = lib.normalizeItem({
        Id: 'movie-2', Name: 'Movie', Type: 'Movie', MediaType: 'Video',
        ParentBackdropItemId: 'parent-2', ParentBackdropImageTag: 'legacy-tag'
    });
    const legacyCandidates = lib.getArtworkCandidates(legacy);
    assert.strictEqual(legacyCandidates.length, 1);
    assert.strictEqual(legacyCandidates[0].itemId, 'parent-2');
    assert.strictEqual(legacyCandidates[0].type, 'Backdrop');
    assert.strictEqual(legacyCandidates[0].tag, 'legacy-tag');

    // Genuinely unavailable artwork yields no candidates -> clean placeholder.
    assert.deepStrictEqual(lib.getArtworkCandidates(lib.normalizeItem({
        Id: 'empty-1', Name: 'No images', Type: 'Episode', MediaType: 'Video'
    })), []);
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

queue('Connection wizard helpers normalize server addresses and choose the right receiver', () => {
    assert.strictEqual(lib.normalizeManualServerUrl('192.168.0.104:8096'), 'http://192.168.0.104:8096');
    assert.strictEqual(lib.normalizeManualServerUrl('http://192.168.0.104:8096/'), 'http://192.168.0.104:8096');
    assert.strictEqual(lib.normalizeManualServerUrl(' https://emby.example.com/emby/ '), 'https://emby.example.com/emby');
    assert.strictEqual(lib.normalizeManualServerUrl('emby.local'), 'http://emby.local');
    assert.strictEqual(lib.normalizeManualServerUrl('ftp://192.168.0.10'), '');
    assert.strictEqual(lib.normalizeManualServerUrl('http://bad host:8096'), '');
    assert.strictEqual(lib.normalizeManualServerUrl(''), '');
    const receivers = [
        { host: '192.168.0.200', port: 8765 },
        { host: '192.168.0.104', port: 9000 }
    ];
    const server = { url: 'http://192.168.0.104:8096' };
    assert.deepStrictEqual(lib.pickReceiverForServer(receivers, server, {}), { host: '192.168.0.104', port: 9000 });
    assert.deepStrictEqual(lib.pickReceiverForServer(receivers, { url: 'http://192.168.0.50:8096' }, {}), { host: '192.168.0.200', port: 8765 });
    assert.deepStrictEqual(lib.pickReceiverForServer([], server, {}), { host: '192.168.0.104', port: 8765 });
    assert.deepStrictEqual(lib.pickReceiverForServer([], { url: 'http://192.168.0.50:8096' }, { host: '10.0.0.8', port: 8766 }),
        { host: '10.0.0.8', port: 8766 });
    assert.strictEqual(lib.pickReceiverForServer([], null, {}), null);
});

queue('Android connection wizard implements discovery, manual validation, login and persistence', () => {
    assert.ok(html.includes('id="connStep1"') && html.includes('id="connStep2"') && html.includes('id="connStep3"'));
    assert.ok(html.includes('id="embyServerList"') && html.includes('id="embyDiscoveryStatus"'));
    assert.ok(html.includes('id="connStep1PrevBtn"') && html.includes('id="connSkipBtn"'));
    assert.ok(html.includes('class="conn-actions conn-actions-centered"'));
    assert.ok(html.includes('id="manualServerInput"') && html.includes('placeholder="http://192.168.0.104:8096"'));
    assert.ok(html.includes('id="connStep2PrevBtn"') && html.includes('id="manualConnectBtn"'));
    assert.ok(html.includes('id="connectForm"') && html.includes('id="usernameInput"') && html.includes('id="passwordInput"') && html.includes('id="connectBtn"'));
    assert.ok(html.includes('id="connServerName"') && html.includes('id="connServerUrl"') && html.includes('id="connStep3PrevBtn"'));
    assert.ok(!html.includes('id="legacyForm"') && !html.includes('id="hostInput"') && !html.includes('id="pinInput"'),
        'old receiver discovery/PIN UI should be removed from the connection page');
    assert.ok(appJs.includes('function openConnectionWizard') && appJs.includes('function showWizardStep') &&
        appJs.includes('function startEmbyDiscovery') && appJs.includes('function probeServerUrl') &&
        appJs.includes('function selectServerCandidate') && appJs.includes('function onManualConnect') &&
        appJs.includes('function onSubmitConnect') && appJs.includes('function requestReceiverDiscovery') &&
        appJs.includes('openConnectionWizard({ step: 1 })'));
    assert.ok(appJs.includes('discoverEmbyServers') && appJs.includes('probeEmbyServer') &&
        appJs.includes('__onEmbyServerDiscovery') && appJs.includes('__onEmbyProbe') &&
        appJs.includes('serverUrl: cfg.embyServerUrl') && appJs.includes('embyServerUrl') &&
        appJs.includes("embyServerName") && appJs.includes('embyServerId'));
    assert.ok(appJs.includes('pickReceiverForServer') && appJs.includes('normalizeManualServerUrl'));
    assert.ok(appJs.includes("snapshot.status === 'expired'") && appJs.includes('openConnectionWizard({') &&
        appJs.includes('step: state.config.embyServerUrl ? 3 : 1'));
    assert.ok(!appJs.includes('function onSubmitLegacyConnect') && !appJs.includes('function testConnection'));
    assert.ok(css.includes('.conn-actions-centered') && css.includes('.conn-server-card') &&
        css.includes('.conn-status') && css.includes('.conn-error'));
    assert.ok(mainActivity.includes('fun discoverEmbyServers()') && mainActivity.includes('fun probeEmbyServer(url: String, callbackId: String)'));
    assert.ok(mainActivity.includes('fun discoverEmbyServerList()') && mainActivity.includes('who is EmbyServer?') &&
        mainActivity.includes('7359') && mainActivity.includes('fun probeEmbyServerInternal(') &&
        mainActivity.includes('/System/Info/Public') && mainActivity.includes('__onEmbyServerDiscovery') &&
        mainActivity.includes('__onEmbyProbe') && mainActivity.includes('normalizeEmbyServerUrl'));
    assert.ok(sessionStore.includes('AndroidKeyStore') && sessionStore.includes('AES/GCM/NoPadding'));
});

queue('Android launcher icon resources derive from the root Assets/Icon.png for debug and release', () => {
    const iconRes = (density, name) => path.join(ROOT, 'android', 'app', 'src', 'main', 'res', 'mipmap-' + density, name);
    for (const density of ['mdpi', 'hdpi', 'xhdpi', 'xxhdpi', 'xxxhdpi']) {
        for (const name of ['ic_launcher.png', 'ic_launcher_round.png', 'ic_launcher_foreground.png']) {
            const file = iconRes(density, name);
            assert.ok(fs.existsSync(file), 'missing ' + file);
            assert.ok(fs.statSync(file).size > 1000, 'icon too small ' + file);
        }
    }
    const adaptive = fs.readFileSync(path.join(ROOT, 'android', 'app', 'src', 'main', 'res', 'mipmap-anydpi-v26', 'ic_launcher.xml'), 'utf8');
    assert.ok(adaptive.includes('@mipmap/ic_launcher_foreground'));
    assert.ok(fs.existsSync(path.join(ROOT, 'Assets', 'Icon.png')));
    const entityStore = fs.readFileSync(path.join(ROOT, 'android', 'app', 'src', 'main', 'AndroidManifest.xml'), 'utf8');
    assert.ok(entityStore.includes('android:icon="@mipmap/ic_launcher"') && entityStore.includes('android:roundIcon="@mipmap/ic_launcher_round"'));
});

function seededRng(seed) {
    let state = (seed >>> 0) || 1;
    return function () {
        state = (Math.imul(state, 1664525) + 1013904223) >>> 0;
        return state / 4294967296;
    };
}

queue('shuffleItems reorders the complete list and guarantees a fresh arrangement each press', () => {
    const original = Array.from({ length: 250 }, (_, i) => ({ id: 'item-' + i, name: 'Item ' + i }));
    const originalIds = original.map(i => i.id);
    const first = lib.shuffleItems(original, seededRng(4242));
    assert.strictEqual(first.length, 250);
    assert.deepStrictEqual(first.map(i => i.id).sort(), originalIds.slice().sort());
    assert.notDeepStrictEqual(first.map(i => i.id), originalIds, 'order must change');
    assert.deepStrictEqual(original.map(i => i.id), originalIds, 'input collection must not be mutated');
    const prev = first.map(i => i.id);
    // Even a constant RNG that would reproduce the same order must yield a fresh layout.
    const second = lib.shuffleItems(first, () => 0, prev);
    assert.notDeepStrictEqual(second.map(i => i.id), prev);
    assert.deepStrictEqual(second.map(i => i.id).sort(), prev.slice().sort());
    // Two-item collection alternates on every press.
    let pair = [{ id: 'a' }, { id: 'b' }];
    pair = lib.shuffleItems(pair, () => 0, ['a', 'b']);
    assert.deepStrictEqual(pair.map(i => i.id), ['b', 'a']);
    pair = lib.shuffleItems(pair, () => 0.99, ['b', 'a']);
    assert.deepStrictEqual(pair.map(i => i.id), ['a', 'b']);
    assert.deepStrictEqual(lib.shuffleItems([], seededRng(1)), []);
    assert.deepStrictEqual(lib.shuffleItems([{ id: 'one' }], seededRng(1)).map(i => i.id), ['one']);
});

function createShuffleHarness(options) {
    options = options || {};
    const native = createFakeNative();
    const movieCount = options.movieCount || 125;
    const movies = Array.from({ length: movieCount }, (_, i) => ({
        Id: 'movie-' + (i + 1), Name: 'Movie ' + (i + 1), Type: 'Movie', MediaType: 'Video',
        ImageTags: { Primary: 'pt-' + i }
    }));
    const series = Array.from({ length: 6 }, (_, i) => ({
        Id: 'series-' + (i + 1), Name: 'Show ' + (i + 1), Type: 'Series', IsFolder: true, ChildCount: 2
    }));
    const seasons = [
        { Id: 'season-1-1', Name: 'Season 1', Type: 'Season', IsFolder: true, IndexNumber: 1 },
        { Id: 'season-1-2', Name: 'Season 2', Type: 'Season', IsFolder: true, IndexNumber: 2 }
    ];
    const episodes = Array.from({ length: 3 }, (_, i) => ({
        Id: 'episode-1-1-' + (i + 1), Name: 'Episode ' + (i + 1), Type: 'Episode', MediaType: 'Video'
    }));
    const artists = Array.from({ length: 7 }, (_, i) => ({
        Id: 'artist-' + (i + 1), Name: 'Artist ' + (i + 1), Type: 'MusicArtist', IsFolder: true, ChildCount: 1
    }));
    const albums = [
        { Id: 'album-1-1', Name: 'Album 1', Type: 'MusicAlbum', IsFolder: true },
        { Id: 'album-1-2', Name: 'Album 2', Type: 'MusicAlbum', IsFolder: true }
    ];
    const tracks = Array.from({ length: 5 }, (_, i) => ({
        Id: 'track-1-1-' + (i + 1), Name: 'Track ' + (i + 1), Type: 'Audio', MediaType: 'Audio'
    }));
    const byParent = {
        'lib-movies': movies,
        'lib-tv': series,
        'series-1': seasons,
        'season-1-1': episodes,
        'lib-music': artists,
        'artist-1': albums,
        'album-1-1': tracks
    };
    const requests = [];
    let failStartIndex = options.failStartIndex;
    let failWith401StartIndex = -1;
    native.handler = (method, url) => {
        requests.push({ method, url });
        const [pathPart, queryPart] = url.split('?');
        const params = new URLSearchParams(queryPart || '');
        if (pathPart === '/Users/u1') {
            return { status: 200, body: JSON.stringify({ Id: 'u1', Name: 'Alice', ServerId: 'srv-1' }), error: '' };
        }
        if (pathPart === '/Users/u1/Views') {
            return {
                status: 200,
                body: JSON.stringify({
                    Items: [
                        { Id: 'lib-movies', Name: 'Movies', Type: 'CollectionFolder', CollectionType: 'movies', ChildCount: movies.length },
                        { Id: 'lib-tv', Name: 'TV Shows', Type: 'CollectionFolder', CollectionType: 'tvshows', ChildCount: series.length },
                        { Id: 'lib-music', Name: 'Music', Type: 'CollectionFolder', CollectionType: 'music', ChildCount: artists.length }
                    ], TotalRecordCount: 3
                }), error: ''
            };
        }
        if (pathPart === '/Users/u1/Items') {
            const parent = params.get('ParentId');
            const start = Number(params.get('StartIndex') || 0);
            const limit = Number(params.get('Limit') || 60);
            if (start === failWith401StartIndex) return { status: 401, body: '', error: '' };
            if (start === failStartIndex) {
                failStartIndex = undefined;
                return { status: 503, body: '', error: '' };
            }
            const list = byParent[parent] || [];
            return {
                status: 200,
                body: JSON.stringify({ Items: list.slice(start, start + limit), TotalRecordCount: list.length }),
                error: ''
            };
        }
        return { status: 404, body: '{}', error: '' };
    };
    const session = lib.createEmbySessionManager({ native });
    const controller = lib.createLibraryController({ session, rng: options.rng || seededRng(20261221) });
    return {
        native, session, controller, requests, movies, series, seasons, episodes, artists, albums, tracks,
        set401At(startIndex) { failWith401StartIndex = startIndex; }
    };
}

queue('Library Shuffle loads the full collection, paginates client-side and reshuffles every press', async () => {
    const h = createShuffleHarness();
    await h.session.signInFromReceiver({ serverUrl: 'http://host:8096', accessToken: 'tok', userId: 'u1', userName: 'Alice', serverId: 'srv-1' });
    await h.controller.open();
    await h.controller.selectLibrary('lib-movies');
    let state = h.controller.getState();
    assert.strictEqual(state.sortMode, 'name');
    assert.strictEqual(state.items.length, 60);
    assert.strictEqual(state.items[0].id, 'movie-1');

    await h.controller.setSortMode('shuffle');
    state = h.controller.getState();
    assert.strictEqual(state.sortMode, 'shuffle');
    assert.strictEqual(state.loading, false);
    assert.strictEqual(state.items.length, 60, 'first shuffled page size preserved');
    assert.strictEqual(state.total, 125, 'entire collection counted');
    assert.strictEqual(state.hasMore, true);
    const shuffleFetch = h.requests.filter(r => r.url.includes('/Items?')).slice(-1)[0];
    assert.ok(shuffleFetch.url.includes('Limit=200'), 'shuffle fetches full collection pages, not only visible 60');
    const requestsAfterShuffle = h.requests.length;

    await h.controller.loadMore();
    state = h.controller.getState();
    assert.strictEqual(state.items.length, 120);
    assert.strictEqual(state.hasMore, true);
    await h.controller.loadMore();
    state = h.controller.getState();
    assert.strictEqual(state.items.length, 125);
    assert.strictEqual(state.hasMore, false);
    assert.strictEqual(h.requests.length, requestsAfterShuffle, 'shuffle pagination is client-side over the full shuffled collection');
    const fullOrder1 = state.items.map(i => i.id);
    assert.strictEqual(new Set(fullOrder1).size, 125, 'no duplicate items after shuffle');
    assert.deepStrictEqual(fullOrder1.slice().sort(), h.movies.map(m => m.Id).sort(), 'every collection item included');
    assert.notDeepStrictEqual(fullOrder1, h.movies.map(m => m.Id), 'order differs from server order');

    // Press Shuffle again: immediate fresh arrangement of the entire 125-item collection.
    const versionBefore = state.orderVersion;
    const shufflePromise = h.controller.shuffleAgain();
    state = h.controller.getState();
    assert.ok(state.orderVersion > versionBefore, 'order version advances immediately');
    assert.strictEqual(state.items.length, 60, 'grid resets to first page immediately');
    assert.strictEqual(state.total, 125);
    assert.strictEqual(state.hasMore, true);
    assert.strictEqual(await shufflePromise, true);
    await h.controller.loadMore();
    await h.controller.loadMore();
    const fullOrder2 = h.controller.getState().items.map(i => i.id);
    assert.notDeepStrictEqual(fullOrder2, fullOrder1, 'second press produces a fresh arrangement');
    assert.deepStrictEqual(fullOrder2.slice().sort(), fullOrder1.slice().sort());
    assert.strictEqual(h.requests.length, requestsAfterShuffle, 'reshuffle needs no extra server requests');

    await h.controller.shuffleAgain();
    await h.controller.loadMore();
    await h.controller.loadMore();
    const fullOrder3 = h.controller.getState().items.map(i => i.id);
    assert.notDeepStrictEqual(fullOrder3, fullOrder2, 'every press produces a new arrangement');
    assert.deepStrictEqual(fullOrder3.slice().sort(), fullOrder1.slice().sort());

    // Returning to Name restores normal server-sorted pagination.
    await h.controller.setSortMode('name');
    state = h.controller.getState();
    assert.strictEqual(state.sortMode, 'name');
    assert.strictEqual(state.items.length, 60);
    assert.strictEqual(state.items[0].id, 'movie-1');
    assert.strictEqual(state.total, 125);
});

queue('Shuffle works across TV Shows, nested seasons/episodes, and Music libraries/albums', async () => {
    const h = createShuffleHarness();
    await h.session.signInFromReceiver({ serverUrl: 'http://host:8096', accessToken: 'tok', userId: 'u1', userName: 'Alice', serverId: 'srv-1' });
    await h.controller.open();

    await h.controller.selectLibrary('lib-tv');
    await h.controller.setSortMode('shuffle');
    let state = h.controller.getState();
    assert.strictEqual(state.sortMode, 'shuffle');
    assert.strictEqual(state.items.length, 6);
    assert.deepStrictEqual(state.items.map(i => i.id).sort(), h.series.map(s => s.Id).sort());
    assert.notDeepStrictEqual(state.items.map(i => i.id), h.series.map(s => s.Id));
    const seriesOrder1 = state.items.map(i => i.id);
    await h.controller.shuffleAgain();
    state = h.controller.getState();
    assert.notDeepStrictEqual(state.items.map(i => i.id), seriesOrder1);
    assert.deepStrictEqual(state.items.map(i => i.id).sort(), h.series.map(s => s.Id).sort());

    // Enter a shuffled Series -> Seasons remain shuffled and the Shuffle button state remains active.
    const seriesItem = state.items.find(i => i.id === 'series-1');
    const nav = await h.controller.openItem(seriesItem);
    assert.strictEqual(nav.action, 'navigate');
    state = h.controller.getState();
    assert.strictEqual(state.path.length, 2);
    assert.deepStrictEqual(state.items.map(i => i.id).sort(), h.seasons.map(s => s.Id).sort());
    const seasonOrder1 = state.items.map(i => i.id);
    await h.controller.shuffleAgain();
    state = h.controller.getState();
    assert.notDeepStrictEqual(state.items.map(i => i.id), seasonOrder1, '2-item season list also gets a fresh press order');
    const seasonItem = state.items.find(i => i.id === 'season-1-1');
    await h.controller.openItem(seasonItem);
    state = h.controller.getState();
    assert.deepStrictEqual(state.items.map(i => i.id).sort(), h.episodes.map(e => e.Id).sort());

    // Switch directly to Music while Shuffle is still selected.
    await h.controller.selectLibrary('lib-music');
    state = h.controller.getState();
    assert.strictEqual(state.sortMode, 'shuffle');
    assert.strictEqual(state.path.length, 1);
    assert.deepStrictEqual(state.items.map(i => i.id).sort(), h.artists.map(a => a.Id).sort());
    const musicOrder1 = state.items.map(i => i.id);
    await h.controller.shuffleAgain();
    state = h.controller.getState();
    const musicOrder2 = state.items.map(i => i.id);
    assert.notDeepStrictEqual(musicOrder2, musicOrder1);
    assert.deepStrictEqual(musicOrder2.slice().sort(), h.artists.map(a => a.Id).sort());

    // Music artist -> albums -> tracks also shuffle correctly.
    const artistItem = state.items.find(i => i.id === 'artist-1');
    await h.controller.openItem(artistItem);
    state = h.controller.getState();
    assert.deepStrictEqual(state.items.map(i => i.id).sort(), h.albums.map(a => a.Id).sort());
    const albumItem = state.items.find(i => i.id === 'album-1-1');
    await h.controller.openItem(albumItem);
    state = h.controller.getState();
    assert.deepStrictEqual(state.items.map(i => i.id).sort(), h.tracks.map(t => t.Id).sort());
    assert.strictEqual(state.items.length, 5);
});

queue('Shuffle handles multi-page fetch failures, expiry and retry without corrupting state', async () => {
    const h = createShuffleHarness({ movieCount: 450, failStartIndex: 200, rng: seededRng(7) });
    await h.session.signInFromReceiver({ serverUrl: 'http://host:8096', accessToken: 'tok', userId: 'u1', userName: 'Alice', serverId: 'srv-1' });
    await h.controller.open();
    await h.controller.selectLibrary('lib-movies');
    await h.controller.setSortMode('shuffle');
    let state = h.controller.getState();
    assert.ok(state.error && state.error.code === 'HTTP_503');
    assert.strictEqual(state.loading, false);
    assert.strictEqual(state.items.length, 0);
    assert.strictEqual(state.total, 0);
    assert.strictEqual(state.hasMore, false);

    await h.controller.retry();
    state = h.controller.getState();
    assert.strictEqual(state.error, null);
    assert.strictEqual(state.total, 450);
    assert.strictEqual(state.items.length, 60);
    assert.strictEqual(state.hasMore, true);
    const fetchRequests = h.requests.filter(r => r.url.includes('/Items?'));
    assert.ok(fetchRequests.some(r => r.url.includes('StartIndex=0') && r.url.includes('Limit=200')));
    assert.ok(fetchRequests.some(r => r.url.includes('StartIndex=200') && r.url.includes('Limit=200')));
    assert.ok(fetchRequests.some(r => r.url.includes('StartIndex=400') && r.url.includes('Limit=200')));
    await h.controller.loadMore();
    await h.controller.loadMore();
    state = h.controller.getState();
    assert.strictEqual(state.items.length, 180);

    const h2 = createShuffleHarness({ movieCount: 450, rng: seededRng(9) });
    await h2.session.signInFromReceiver({ serverUrl: 'http://host:8096', accessToken: 'tok', userId: 'u1', userName: 'Alice', serverId: 'srv-1' });
    await h2.controller.open();
    await h2.controller.selectLibrary('lib-movies');
    // Force second fetch page of shuffle to return 401 (session expiry).
    const originalHandler = h2.native.handler;
    h2.native.handler = (method, url) => {
        if (url.includes('/Items?') && url.includes('StartIndex=200')) return { status: 401, body: '', error: '' };
        return originalHandler(method, url);
    };
    await h2.controller.setSortMode('shuffle');
    await new Promise(resolve => setTimeout(resolve, 5));
    assert.strictEqual(h2.session.status(), 'expired');
    state = h2.controller.getState();
    assert.strictEqual(state.loading, false);
    assert.strictEqual(state.error, null);
    assert.strictEqual(state.items.length, 0);
});

queue('Android library UI exposes Shuffle sort option, conditional Shuffle button and handlers', () => {
    assert.ok(html.includes('id="librarySortControl"'));
    assert.ok(html.includes('data-sort="name"') && html.includes('data-sort="shuffle"'));
    assert.ok(html.includes('id="libraryShuffleBtn"'));
    assert.ok(html.includes('id="i-shuffle"'));
    assert.ok(html.includes('data-sort="shuffle" aria-pressed="false">Shuffle</button>'));
    assert.ok(appJs.includes('librarySortControl') && appJs.includes('libraryShuffleBtn') &&
        appJs.includes('setSortMode') && appJs.includes('shuffleAgain') &&
        appJs.includes('data-sort') && appJs.includes('Shuffling '));
    assert.ok(appJs.includes("snap.sortMode || 'name'") && appJs.includes('snap.orderVersion'));
    assert.ok(libraryJs.includes('function shuffleItems') && libraryJs.includes('function loadShuffledCollection') &&
        libraryJs.includes('function shuffleAgain') && libraryJs.includes('function setSortMode'));
    assert.ok(css.includes('.shuffle-btn') && css.includes('.library-filter-row') && css.includes('.library-sort-row'));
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
    assert.ok(appJs.includes('__onEmbyImageResult') && appJs.includes('nativeEmbyImage') &&
        appJs.includes('getEmbyImage') && appJs.includes('usingNativeArtwork'),
        'artwork must load through the native bridge with proxy fallback');
    assert.ok(!appJs.includes('accessToken') || !/localStorage\.setItem\([^)]*accessToken/.test(appJs), 'access token must not be written to localStorage');
    assert.ok(css.includes('.library-grid') && css.includes('.media-art') && css.includes('.size-btn') &&
        css.includes('.library-entry') && css.includes('.library-state') && css.includes('backdrop-filter'));
    assert.ok(mainActivity.includes('fun saveEmbySession') && mainActivity.includes('fun getEmbySessionInfo') &&
        mainActivity.includes('fun embyRequest') && mainActivity.includes('fun clearEmbySession') &&
        mainActivity.includes('fun openExternalUrl') && mainActivity.includes('/emby-image') &&
        mainActivity.includes('X-Emby-Token') && mainActivity.includes('proxyEmbyImage'));
    assert.ok(mainActivity.includes('fun getEmbyImage') && mainActivity.includes('__onEmbyImageResult') &&
        mainActivity.includes('dataUrl') && mainActivity.includes('Base64.encodeToString') &&
        mainActivity.includes('currentEmbySession') && mainActivity.includes('GZIPInputStream'),
        'native artwork data-URL fallback and session recovery must exist');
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
