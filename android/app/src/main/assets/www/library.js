/* Media Remote — Emby library browsing, session, artwork and grid logic.
 *
 * Pure, dependency-free module shared by the Android WebView UI and the
 * code-level Node tests. It contains no network primitives of its own: all
 * authenticated Emby requests go through the native bridge (secure token
 * storage + HTTP client), which also proxies artwork so the token never
 * appears in image URLs or DOM.
 */
(function (root) {
    'use strict';

    var PAGE_SIZE = 60;
    var SHUFFLE_FETCH_LIMIT = 200;
    var SORT_MODES = ['name', 'shuffle'];
    var MAX_COLUMNS = 2;
    var MAX_VISIBLE_ROWS = 2;
    var DEFAULT_SIZE = 'large';
    var POTPLAYER_URL = 'https://potplayer.tv/';
    var FIELDS = [
        'PrimaryImageAspectRatio', 'Overview', 'ProductionYear', 'RunTimeTicks',
        'MediaSources', 'Path', 'ParentIndexNumber', 'IndexNumber', 'SeriesName',
        'SeriesId', 'SeasonId', 'SeriesPrimaryImageTag',
        'AlbumId', 'AlbumPrimaryImageTag', 'Album', 'AlbumArtist', 'Artists',
        'ChildCount', 'CollectionType',
        'ImageTags', 'BackdropImageTags',
        'PrimaryImageItemId', 'PrimaryImageTag',
        'ParentThumbItemId', 'ParentThumbImageTag',
        'ParentBackdropItemId', 'ParentBackdropImageTags', 'ParentBackdropImageTag'
    ].join(',');

    var ARTWORK_SIZES = {
        medium: { id: 'medium', label: 'Medium', minTileWidth: 110, gap: 8, captionHeight: 34, maxColumns: 2 },
        large: { id: 'large', label: 'Large', minTileWidth: 136, gap: 10, captionHeight: 42, maxColumns: 2 },
        'extra-large': { id: 'extra-large', label: 'Extra Large', minTileWidth: 210, gap: 12, captionHeight: 48, maxColumns: 2 }
    };
    var SIZE_ORDER = ['medium', 'large', 'extra-large'];

    var CONTAINER_TYPES = {
        series: true, season: true, musicartist: true, musicalbum: true, folder: true,
        boxset: true, collectionfolder: true, userview: true, photoalbum: true,
        playlist: true, channel: true, tvchannel: true
    };

    function clamp(value, min, max) {
        value = Number(value);
        if (!isFinite(value)) value = min;
        return Math.max(min, Math.min(max, value));
    }

    function normalizeSize(size) {
        var id = String(size || '').toLowerCase().replace(/_/g, '-');
        if (id === 'extralarge' || id === 'extra large') id = 'extra-large';
        return ARTWORK_SIZES[id] ? id : DEFAULT_SIZE;
    }

    /** Normalize the manual Emby server address (accepts host[:port] or full http(s) URL). */
    function normalizeManualServerUrl(input) {
        var text = String(input == null ? '' : input).trim();
        if (!text || text.length > 320 || /\s/.test(text)) return '';
        if (!/^[a-z][a-z0-9+.-]*:\/\//i.test(text)) text = 'http://' + text;
        try {
            var parsed = new URL(text);
            if (parsed.protocol !== 'http:' && parsed.protocol !== 'https:') return '';
            if (!parsed.hostname) return '';
            var path = parsed.pathname && parsed.pathname !== '/' ? parsed.pathname.replace(/\/+$/, '') : '';
            return parsed.protocol + '//' + parsed.host + path;
        } catch (e) {
            return '';
        }
    }

    /**
     * Choose the Windows Emby Remote receiver for a selected Emby server:
     * prefer a receiver on the same host, then the saved receiver, then the
     * first discovered receiver, then same-host:8765 as a last-resort fallback.
     */
    function pickReceiverForServer(receivers, server, savedConfig) {
        var list = Array.isArray(receivers) ? receivers.filter(function (r) {
            return r && typeof r.host === 'string' && r.host;
        }) : [];
        var serverHost = '';
        try { if (server && server.url) serverHost = new URL(server.url).hostname.toLowerCase(); }
        catch (e) { serverHost = ''; }
        if (serverHost) {
            for (var i = 0; i < list.length; i++) {
                if (String(list[i].host).toLowerCase() === serverHost) {
                    return { host: list[i].host, port: Number(list[i].port) || 8765 };
                }
            }
        }
        if (savedConfig && savedConfig.host) {
            for (var j = 0; j < list.length; j++) {
                if (String(list[j].host) === savedConfig.host &&
                    Number(list[j].port) === Number(savedConfig.port)) {
                    return { host: list[j].host, port: Number(list[j].port) || 8765 };
                }
            }
        }
        if (list.length) return { host: list[0].host, port: Number(list[0].port) || 8765 };
        if (savedConfig && savedConfig.host) {
            return { host: savedConfig.host, port: Number(savedConfig.port) || 8765 };
        }
        if (serverHost) return { host: serverHost, port: 8765 };
        return null;
    }

    function normalizeBaseUrl(url) {
        var text = String(url == null ? '' : url).trim();
        if (!/^https?:\/\//i.test(text)) return '';
        try {
            var parsed = new URL(text);
            if (!parsed.hostname) return '';
            return (parsed.protocol + '//' + parsed.host + parsed.pathname).replace(/\/+$/, '');
        } catch (e) {
            return '';
        }
    }

    // ---------------------------------------------------------------------
    // Emby query/path builders + normalization
    // ---------------------------------------------------------------------

    function buildLibrariesPath(userId) {
        return '/Users/' + encodeURIComponent(String(userId || '')) + '/Views?IncludeExternalContent=false';
    }

    function buildUserPath(userId) {
        return '/Users/' + encodeURIComponent(String(userId || ''));
    }

    function getDefaultChildType(container) {
        if (!container) return null;
        var type = String(container.type || '').toLowerCase();
        if (type === 'series') return 'Season';
        if (type === 'season') return 'Episode';
        if (type === 'musicartist') return 'MusicAlbum';
        if (type === 'musicalbum') return 'Audio';
        var collection = String(container.collectionType || '').toLowerCase();
        if (!collection) return null;
        switch (collection) {
            case 'movies': return 'Movie';
            case 'tvshows': return 'Series';
            case 'music': return 'MusicArtist';
            case 'musicvideos': return 'MusicVideo';
            case 'homevideos': return 'Video';
            case 'boxsets': return 'BoxSet';
            case 'books': return 'Book';
            case 'photos': return 'Photo';
            default: return null;
        }
    }

    function buildItemsPath(options) {
        options = options || {};
        var container = options.container || null;
        var includeType = getDefaultChildType(container);
        var isLibraryRoot = options.isLibraryRoot === true;
        var recursive = isLibraryRoot && !!includeType;
        var startIndex = Math.max(0, Math.floor(Number(options.startIndex) || 0));
        var limit = clamp(Number(options.limit) || PAGE_SIZE, 1, 200);
        var sortBy = 'SortName';
        if (includeType === 'Episode') sortBy = 'ParentIndexNumber,IndexNumber';
        else if (includeType === 'Season') sortBy = 'IndexNumber';
        else if (includeType === 'Audio') sortBy = 'IndexNumber,SortName';
        var params = [];
        function add(key, value) {
            if (value === null || value === undefined || value === '') return;
            params.push(encodeURIComponent(key) + '=' + encodeURIComponent(String(value)));
        }
        add('ParentId', options.parentId || (container && container.id) || '');
        add('StartIndex', startIndex);
        add('Limit', limit);
        add('SortBy', sortBy);
        add('SortOrder', 'Ascending');
        add('Recursive', recursive ? 'true' : 'false');
        add('IncludeItemTypes', includeType || '');
        add('Fields', FIELDS);
        add('EnableImages', 'true');
        add('EnableUserData', 'true');
        add('ImageTypeLimit', '1');
        add('EnableImageTypes', 'Primary,Backdrop,Thumb');
        return '/Users/' + encodeURIComponent(String(options.userId || '')) + '/Items?' + params.join('&');
    }

    function normalizeImageTags(raw) {
        var tags = {};
        if (raw && typeof raw === 'object') {
            for (var key in raw) {
                if (Object.prototype.hasOwnProperty.call(raw, key) &&
                    typeof raw[key] === 'string' && raw[key]) {
                    tags[key] = raw[key];
                }
            }
        }
        return tags;
    }

    function normalizeLibrary(raw) {
        if (!raw || typeof raw !== 'object') return null;
        var id = typeof raw.Id === 'string' ? raw.Id : (typeof raw.id === 'string' ? raw.id : '');
        if (!id) return null;
        var collectionType = String(raw.CollectionType || raw.collectionType || '').toLowerCase();
        var type = String(raw.Type || raw.type || 'CollectionFolder');
        return {
            id: id,
            name: String(raw.Name || raw.name || 'Library'),
            type: type,
            collectionType: collectionType,
            childCount: Number(raw.ChildCount != null ? raw.ChildCount : raw.childCount) || 0,
            imageTags: normalizeImageTags(raw.ImageTags || raw.imageTags),
            primaryImageAspectRatio: Number(raw.PrimaryImageAspectRatio != null
                ? raw.PrimaryImageAspectRatio : raw.primaryImageAspectRatio) || 0,
            isLibraryRoot: true
        };
    }

    function normalizeItem(raw) {
        if (!raw || typeof raw !== 'object') return null;
        var id = typeof raw.Id === 'string' ? raw.Id : (typeof raw.id === 'string' ? raw.id : '');
        if (!id) return null;
        var type = String(raw.Type || raw.type || '');
        var typeLower = type.toLowerCase();
        var mediaType = String(raw.MediaType || raw.mediaType || '');
        var isAudio = mediaType.toLowerCase() === 'audio' || typeLower === 'audio';
        var isFolder = raw.IsFolder === true || raw.isFolder === true || CONTAINER_TYPES[typeLower] === true;
        var isVideoType = {
            movie: true, episode: true, video: true, musicvideo: true, trailer: true, boxset: false
        }[typeLower] === true;
        var backdropTags = Array.isArray(raw.BackdropImageTags) ? raw.BackdropImageTags.slice() :
            (Array.isArray(raw.backdropImageTags) ? raw.backdropImageTags.slice() : []);
        var parentBackdropTags = Array.isArray(raw.ParentBackdropImageTags)
            ? raw.ParentBackdropImageTags.filter(function (t) { return typeof t === 'string' && t; })
            : (Array.isArray(raw.parentBackdropImageTags) ? raw.parentBackdropImageTags.filter(function (t) {
                return typeof t === 'string' && t;
            }) : []);
        var singleParentBackdropTag = String(raw.ParentBackdropImageTag || raw.parentBackdropImageTag || '');
        if (!parentBackdropTags.length && singleParentBackdropTag) parentBackdropTags.push(singleParentBackdropTag);
        return {
            id: id,
            name: String(raw.Name || raw.name || 'Untitled'),
            type: type,
            typeLower: typeLower,
            mediaType: mediaType,
            collectionType: String(raw.CollectionType || raw.collectionType || '').toLowerCase(),
            isFolder: isFolder,
            seriesId: String(raw.SeriesId || raw.seriesId || ''),
            seasonId: String(raw.SeasonId || raw.seasonId || ''),
            seriesName: String(raw.SeriesName || raw.seriesName || ''),
            albumId: String(raw.AlbumId || raw.albumId || ''),
            seriesPrimaryImageTag: String(raw.SeriesPrimaryImageTag || raw.seriesPrimaryImageTag || ''),
            albumPrimaryImageTag: String(raw.AlbumPrimaryImageTag || raw.albumPrimaryImageTag || ''),
            primaryImageItemId: String(raw.PrimaryImageItemId || raw.primaryImageItemId || ''),
            primaryImageTag: String(raw.PrimaryImageTag || raw.primaryImageTag || ''),
            parentThumbItemId: String(raw.ParentThumbItemId || raw.parentThumbItemId || ''),
            parentThumbImageTag: String(raw.ParentThumbImageTag || raw.parentThumbImageTag || ''),
            parentIndexNumber: raw.ParentIndexNumber != null ? Number(raw.ParentIndexNumber) : null,
            indexNumber: raw.IndexNumber != null ? Number(raw.IndexNumber) : null,
            productionYear: Number(raw.ProductionYear || raw.productionYear) || 0,
            runTimeTicks: Number(raw.RunTimeTicks || raw.runTimeTicks) || 0,
            overview: String(raw.Overview || raw.overview || ''),
            childCount: Number(raw.ChildCount != null ? raw.ChildCount : raw.childCount) || 0,
            imageTags: normalizeImageTags(raw.ImageTags || raw.imageTags),
            backdropImageTags: backdropTags,
            parentBackdropItemId: String(raw.ParentBackdropItemId || raw.parentBackdropItemId || ''),
            parentBackdropImageTags: parentBackdropTags,
            parentBackdropImageTag: parentBackdropTags.length ? parentBackdropTags[0] : singleParentBackdropTag,
            primaryImageAspectRatio: Number(raw.PrimaryImageAspectRatio != null
                ? raw.PrimaryImageAspectRatio : raw.primaryImageAspectRatio) || 0,
            playable: !isFolder && (isAudio || isVideoType || mediaType.length > 0),
            isAudio: isAudio,
            isVideo: !isAudio && isVideoType
        };
    }

    function normalizeItemsResponse(body) {
        var items = [];
        var list = body && Array.isArray(body.Items) ? body.Items :
            (body && Array.isArray(body.items) ? body.items : []);
        for (var i = 0; i < list.length; i++) {
            var item = normalizeItem(list[i]);
            if (item) items.push(item);
        }
        var total = body && (body.TotalRecordCount != null ? body.TotalRecordCount : body.totalRecordCount);
        total = Number(total);
        if (!isFinite(total) || total < items.length) total = items.length;
        return { items: items, total: total };
    }

    function normalizeLibrariesResponse(body) {
        var list = body && Array.isArray(body.Items) ? body.Items :
            (body && Array.isArray(body.items) ? body.items : []);
        var libraries = [];
        for (var i = 0; i < list.length; i++) {
            var library = normalizeLibrary(list[i]);
            if (library) libraries.push(library);
        }
        // Real libraries only: skip collections/views that are not browsable media libraries.
        return libraries;
    }

    function libraryKind(library) {
        if (!library) return 'mixed';
        return String(library.collectionType || '').toLowerCase() || 'mixed';
    }

    // ---------------------------------------------------------------------
    // Artwork URLs + aspect ratios (real Emby tags only)
    // ---------------------------------------------------------------------

    /**
     * Build the ordered artwork fallback chain using real Emby image tags only.
     * Movies/TV use Primary -> Thumb -> inherited/Series Primary -> own Backdrop
     * -> parent Backdrop; episodes prefer their own thumbnail/backdrop before a
     * portrait series poster; music tracks fall back to their album primary
     * cover. Items with no genuine artwork return [] (clean placeholder).
     */
    function getArtworkCandidates(item) {
        if (!item) return [];
        var candidates = [];
        var id = item.id || '';
        var tags = item.imageTags || {};
        var seen = {};
        function push(itemId, type, tag, index) {
            itemId = String(itemId || '');
            type = String(type || 'Primary');
            tag = tag == null ? '' : String(tag);
            if (!itemId || !tag) return;
            var imgIndex = Number(index);
            if (!isFinite(imgIndex) || imgIndex < 0) imgIndex = 0;
            var key = itemId + '|' + type + '|' + imgIndex;
            if (seen[key]) return;
            seen[key] = true;
            var candidate = { itemId: itemId, type: type, tag: tag };
            if (imgIndex > 0) candidate.index = Math.floor(imgIndex);
            candidates.push(candidate);
        }
        var typeLower = String(item.typeLower || '').toLowerCase();
        var isEpisode = typeLower === 'episode' || typeLower === 'video' || typeLower === 'musicvideo' || typeLower === 'trailer';
        var isAudio = item.isAudio === true || typeLower === 'audio';
        var parentBackdropTag = '';
        if (Array.isArray(item.parentBackdropImageTags) && item.parentBackdropImageTags.length) {
            parentBackdropTag = item.parentBackdropImageTags[0];
        } else if (item.parentBackdropImageTag) {
            parentBackdropTag = item.parentBackdropImageTag;
        }
        var parentBackdropItemId = item.parentBackdropItemId || item.seriesId || item.seasonId || '';
        var parentThumbItemId = item.parentThumbItemId || item.seasonId || item.seriesId || '';
        var primaryImageId = item.primaryImageItemId ||
            (item.primaryImageTag ? (item.seriesId || item.seasonId || id) : id);

        push(id, 'Primary', tags.Primary);
        if (isEpisode) {
            push(id, 'Thumb', tags.Thumb);
            push(primaryImageId, 'Primary', item.primaryImageTag);
            push(parentThumbItemId, 'Thumb', item.parentThumbImageTag);
            if (Array.isArray(item.backdropImageTags) && item.backdropImageTags.length) {
                push(id, 'Backdrop', item.backdropImageTags[0], 0);
            }
            if (parentBackdropTag) push(parentBackdropItemId, 'Backdrop', parentBackdropTag, 0);
            push(item.seriesId, 'Primary', item.seriesPrimaryImageTag);
        } else if (isAudio) {
            push(primaryImageId, 'Primary', item.primaryImageTag);
            push(item.seriesId, 'Primary', item.seriesPrimaryImageTag);
            push(item.albumId, 'Primary', item.albumPrimaryImageTag);
            push(id, 'Thumb', tags.Thumb);
            push(parentThumbItemId, 'Thumb', item.parentThumbImageTag);
            if (Array.isArray(item.backdropImageTags) && item.backdropImageTags.length) {
                push(id, 'Backdrop', item.backdropImageTags[0], 0);
            }
            if (parentBackdropTag) push(parentBackdropItemId, 'Backdrop', parentBackdropTag, 0);
        } else {
            push(id, 'Thumb', tags.Thumb);
            push(primaryImageId, 'Primary', item.primaryImageTag);
            if (Array.isArray(item.backdropImageTags) && item.backdropImageTags.length) {
                push(id, 'Backdrop', item.backdropImageTags[0], 0);
            }
            if (parentBackdropTag) push(parentBackdropItemId, 'Backdrop', parentBackdropTag, 0);
            push(item.seriesId, 'Primary', item.seriesPrimaryImageTag);
            push(item.albumId, 'Primary', item.albumPrimaryImageTag);
            push(parentThumbItemId, 'Thumb', item.parentThumbImageTag);
        }
        return candidates;
    }

    function buildImageProxyUrl(itemId, candidate, maxWidth) {
        var width = Math.round(clamp(Number(maxWidth) || 320, 64, 1600));
        // Candidate fallbacks may point at a parent item (series poster, album
        // cover, parent backdrop); use that item id rather than the child id.
        var targetItemId = (candidate && candidate.itemId) ? candidate.itemId : itemId;
        var parts = [
            'itemId=' + encodeURIComponent(String(targetItemId || '')),
            'type=' + encodeURIComponent(String((candidate && candidate.type) || 'Primary')),
            'maxWidth=' + width,
            'v=2'
        ];
        if (candidate && candidate.index !== undefined && Number(candidate.index) > 0) {
            parts.push('index=' + Math.floor(Number(candidate.index)));
        }
        if (candidate && candidate.tag) parts.push('tag=' + encodeURIComponent(String(candidate.tag)));
        return '/emby-image?' + parts.join('&');
    }

    function isEpisodeLike(item) {
        if (!item) return false;
        return item.typeLower === 'episode' || item.typeLower === 'video' || item.typeLower === 'musicvideo';
    }

    function getAspectRatio(item, containerKind) {
        if (item && item.primaryImageAspectRatio > 0.2 && item.primaryImageAspectRatio < 3.2) {
            return item.primaryImageAspectRatio;
        }
        if (item) {
            if (isEpisodeLike(item)) return 16 / 9;
            if (item.typeLower === 'audio' || item.typeLower === 'musicartist' ||
                item.typeLower === 'musicalbum' || item.isAudio) return 1;
            if (item.typeLower === 'movie' || item.typeLower === 'series' ||
                item.typeLower === 'season' || item.typeLower === 'book' ||
                item.typeLower === 'boxset') return 2 / 3;
        }
        var kind = String(containerKind || '').toLowerCase();
        if (kind === 'music') return 1;
        if (kind === 'musicvideos' || kind === 'homevideos') return 16 / 9;
        if (kind === 'photos') return 1;
        return 2 / 3;
    }

    function getContainerAspect(items, containerKind, container) {
        if (container && String(container.type || '').toLowerCase() === 'season') return 2 / 3;
        if (items && items.length) {
            return getAspectRatio(items[0], containerKind);
        }
        return getAspectRatio(null, containerKind);
    }

    function formatDurationTicks(ticks) {
        var totalSeconds = Math.max(0, Math.round((Number(ticks) || 0) / 10000000));
        var hours = Math.floor(totalSeconds / 3600);
        var minutes = Math.floor((totalSeconds % 3600) / 60);
        var mm = (minutes < 10 ? '0' : '') + minutes;
        if (hours > 0) return hours + 'h ' + mm + 'm';
        return minutes + 'm';
    }

    function itemMetaLine(item) {
        if (!item) return '';
        var parts = [];
        if (item.typeLower === 'episode' && item.parentIndexNumber != null && item.indexNumber != null) {
            var s = (item.parentIndexNumber < 10 ? '0' : '') + item.parentIndexNumber;
            var e = (item.indexNumber < 10 ? '0' : '') + item.indexNumber;
            parts.push('S' + s + 'E' + e);
            if (item.seriesName) parts.push(item.seriesName);
        } else if (item.productionYear) {
            parts.push(String(item.productionYear));
        }
        if (item.isFolder && item.childCount > 0) {
            parts.push(item.childCount + (item.typeLower === 'series' ? ' seasons' : ' items'));
        } else if (item.runTimeTicks > 0) {
            parts.push(formatDurationTicks(item.runTimeTicks));
        }
        return parts.join(' · ');
    }

    /**
     * Fisher-Yates shuffle over the entire supplied collection. Returns a new
     * array (input order untouched). When previousOrder is provided (the last
     * shuffled arrangement), guarantees the new arrangement differs for any
     * collection with more than one item, so each Shuffle press is fresh.
     */
    function shuffleItems(items, rng, previousOrder) {
        var list = Array.isArray(items) ? items.slice() : [];
        if (list.length <= 1) return list;
        var random = typeof rng === 'function' ? rng : Math.random;
        function randomUnit() {
            var value = Number(random());
            if (!isFinite(value)) value = 0;
            return Math.max(0, Math.min(0.999999999, value));
        }
        for (var i = list.length - 1; i > 0; i--) {
            var j = Math.floor(randomUnit() * (i + 1));
            var tmp = list[i];
            list[i] = list[j];
            list[j] = tmp;
        }
        if (Array.isArray(previousOrder) && previousOrder.length === list.length) {
            var same = true;
            for (var k = 0; k < list.length; k++) {
                if (list[k].id !== previousOrder[k]) { same = false; break; }
            }
            if (same) {
                var swapAt = 0;
                while (swapAt + 1 < list.length && list[swapAt].id === list[swapAt + 1].id) swapAt++;
                if (swapAt + 1 < list.length) {
                    var t = list[swapAt];
                    list[swapAt] = list[swapAt + 1];
                    list[swapAt + 1] = t;
                } else {
                    list.reverse();
                }
            }
        }
        return list;
    }

    function buildQueueIds(items, index, radius) {
        if (!Array.isArray(items) || index < 0 || index >= items.length) return [];
        var r = Math.max(0, Math.floor(Number(radius == null ? 20 : radius)));
        var start = Math.max(0, index - r);
        var end = Math.min(items.length, index + r + 1);
        var ids = [];
        for (var i = start; i < end; i++) {
            if (items[i] && items[i].id) ids.push(items[i].id);
        }
        return ids;
    }

    // ---------------------------------------------------------------------
    // Grid sizing: max 2 columns and max 2 visible rows (2x2); scroll rest
    // ---------------------------------------------------------------------

    function computeGridMetrics(viewportWidth, viewportHeight, sizeKey, aspectRatio) {
        var size = ARTWORK_SIZES[normalizeSize(sizeKey)];
        var width = Math.max(120, Number(viewportWidth) || 320);
        var height = Math.max(0, Number(viewportHeight) || 0);
        var ratio = Number(aspectRatio);
        if (!isFinite(ratio) || ratio <= 0.2 || ratio >= 4) ratio = 2 / 3;
        var gap = size.gap;
        var maxColumns = Math.min(MAX_COLUMNS, size.maxColumns);
        var colsByWidth = Math.floor((width + gap) / (size.minTileWidth + gap));
        var columns = Math.max(1, Math.min(maxColumns, colsByWidth || 1));
        var tileWidth = Math.max(1, (width - gap * (columns - 1)) / columns);
        var artworkHeight = tileWidth / ratio;
        var rowHeight = artworkHeight + size.captionHeight;
        var rowsAvailable = height > 0 ? Math.floor((height + gap) / (rowHeight + gap)) : MAX_VISIBLE_ROWS;
        var visibleRows = Math.max(1, Math.min(MAX_VISIBLE_ROWS, rowsAvailable || 1));
        var gridMaxHeight = visibleRows * rowHeight + (visibleRows - 1) * gap;
        if (height > 0) gridMaxHeight = Math.min(height, gridMaxHeight);
        return {
            size: size.id,
            columns: columns,
            visibleRows: visibleRows,
            tileWidth: Math.round(tileWidth * 100) / 100,
            artworkHeight: Math.round(artworkHeight * 100) / 100,
            rowHeight: Math.round(rowHeight * 100) / 100,
            gap: gap,
            captionHeight: size.captionHeight,
            gridMaxHeight: Math.round(gridMaxHeight * 100) / 100,
            aspectRatio: ratio
        };
    }

    // ---------------------------------------------------------------------
    // External player configuration helpers
    // ---------------------------------------------------------------------

    function normalizePlayerConfiguration(raw) {
        if (!raw || typeof raw !== 'object') return null;
        var players = [];
        var sourcePlayers = Array.isArray(raw.players) ? raw.players : [];
        for (var i = 0; i < sourcePlayers.length; i++) {
            var p = sourcePlayers[i];
            if (!p || typeof p !== 'object') continue;
            var id = String(p.id || '');
            if (!id) continue;
            var downloadUrl = typeof p.downloadUrl === 'string' && /^https:\/\/potplayer\.tv\/?$/i.test(p.downloadUrl)
                ? POTPLAYER_URL : (id.toLowerCase() === 'potplayer' ? POTPLAYER_URL : '');
            players.push({
                id: id,
                name: String(p.name || id),
                recommended: p.recommended === true || id.toLowerCase() === 'potplayer',
                installed: p.installed === true,
                available: p.available === true,
                selected: p.selected === true,
                supportsInstanceReuse: p.supportsInstanceReuse === true,
                executable: String(p.executable || ''),
                detectedExecutable: String(p.detectedExecutable || ''),
                downloadUrl: downloadUrl,
                note: String(p.note || '')
            });
        }
        return {
            enabled: raw.enabled === true,
            preferredPlayer: String(raw.preferredPlayer || 'PotPlayer'),
            recommendedPlayer: String(raw.recommendedPlayer || 'PotPlayer'),
            recommendedDownloadUrl: POTPLAYER_URL,
            canEnable: raw.canEnable === true,
            message: String(raw.message || ''),
            players: players
        };
    }

    function findPlayer(config, id) {
        if (!config || !Array.isArray(config.players)) return null;
        for (var i = 0; i < config.players.length; i++) {
            if (String(config.players[i].id).toLowerCase() === String(id || '').toLowerCase()) {
                return config.players[i];
            }
        }
        return null;
    }

    function enableBlockReason(config, selectedId, enabled) {
        if (!enabled) return '';
        var player = findPlayer(config, selectedId || (config && config.preferredPlayer));
        if (!player) return 'Select an external player before enabling it.';
        if (!player.available) {
            if (player.recommended || player.id.toLowerCase() === 'potplayer') {
                return 'PotPlayer is not installed on this PC. Install PotPlayer from ' + POTPLAYER_URL +
                    ' or enter its executable path before enabling the external player.';
            }
            return player.name + ' was not found on this PC. Install it or enter its executable path before enabling the external player.';
        }
        return '';
    }

    // ---------------------------------------------------------------------
    // Emby session manager (existing receiver credentials -> secure native store)
    // ---------------------------------------------------------------------

    function createEmbySessionManager(options) {
        options = options || {};
        var native = options.native;
        var onChange = typeof options.onChange === 'function' ? options.onChange : function () { };
        var state = {
            status: 'signed-out', // signed-out | checking | active | expired | offline | invalid
            session: null,        // {serverUrl, userId, userName, serverId}; never contains token
            error: '',
            code: '',
            saved: true
        };

        function snapshot() {
            return {
                status: state.status,
                session: state.session ? {
                    serverUrl: state.session.serverUrl,
                    userId: state.session.userId,
                    userName: state.session.userName,
                    serverId: state.session.serverId
                } : null,
                error: state.error,
                code: state.code,
                saved: state.saved
            };
        }

        function notify() {
            try { onChange(snapshot()); } catch (e) { /* listener errors must not break auth */ }
        }

        async function validate() {
            var session = state.session;
            if (!session) {
                state.status = 'signed-out';
                state.error = '';
                state.code = '';
                return snapshot();
            }
            state.status = 'checking';
            state.error = '';
            state.code = '';
            notify();
            var result;
            try {
                result = await native.request('GET', buildUserPath(session.userId), null);
            } catch (e) {
                result = { status: 0, body: '', error: 'NETWORK_ERROR' };
            }
            if (!result || (!result.status && result.error)) {
                state.status = 'offline';
                state.code = 'EMBY_UNAVAILABLE';
                state.error = 'Cannot reach the Emby server. Check that the server is running and the network connection, then retry.';
                notify();
                return snapshot();
            }
            if (result.status === 401) {
                state.status = 'expired';
                state.code = 'AUTH_EXPIRED';
                state.error = 'Your Emby session expired. Sign in again with your Emby account to continue.';
                try { await native.clear(); } catch (e) { /* ignore */ }
                notify();
                return snapshot();
            }
            if (result.status === 403) {
                state.status = 'expired';
                state.code = 'FORBIDDEN_USER';
                state.error = 'This Emby account is not allowed to browse this server.';
                notify();
                return snapshot();
            }
            if (result.status >= 500) {
                state.status = 'offline';
                state.code = 'EMBY_UNAVAILABLE';
                state.error = 'The Emby server is temporarily unavailable. Retry in a moment.';
                notify();
                return snapshot();
            }
            if (result.status !== 200) {
                state.status = 'invalid';
                state.code = 'SESSION_INVALID';
                state.error = 'The saved Emby session is not valid. Sign in again with your Emby account.';
                try { await native.clear(); } catch (e) { /* ignore */ }
                notify();
                return snapshot();
            }
            var user = null;
            try { user = typeof result.body === 'string' ? JSON.parse(result.body) : result.body; }
            catch (e) { user = null; }
            if (!user || typeof user !== 'object') {
                state.status = 'invalid';
                state.code = 'SESSION_INVALID';
                state.error = 'The Emby server returned an unexpected session response.';
                notify();
                return snapshot();
            }
            var returnedId = String(user.Id || user.id || '');
            var returnedServer = String(user.ServerId || user.serverId || '');
            if (returnedId && returnedId.toLowerCase() !== String(session.userId).toLowerCase()) {
                state.status = 'invalid';
                state.code = 'SESSION_MISMATCH';
                state.error = 'The Emby account does not match this session. Sign in again.';
                state.session = null;
                try { await native.clear(); } catch (e) { /* ignore */ }
                notify();
                return snapshot();
            }
            if (returnedServer && session.serverId &&
                returnedServer.toLowerCase() !== String(session.serverId).toLowerCase()) {
                state.status = 'invalid';
                state.code = 'SERVER_MISMATCH';
                state.error = 'The Emby server does not match this session. Sign in again.';
                state.session = null;
                try { await native.clear(); } catch (e) { /* ignore */ }
                notify();
                return snapshot();
            }
            if (typeof user.Name === 'string' && user.Name) state.session.userName = user.Name;
            state.status = 'active';
            state.code = '';
            state.error = '';
            notify();
            return snapshot();
        }

        /**
         * Authenticate directly against the selected Emby server through the
         * native bridge (POST /Users/AuthenticateByName), validate the returned
         * session token and persist it in the Keystore store. The access token
         * never reaches JavaScript; only non-secret session info is returned.
         */
        async function signInDirect(serverUrl, username, password) {
            var normalizedServer = normalizeBaseUrl(serverUrl);
            var trimmedUser = String(username == null ? '' : username).trim();
            var rawPassword = String(password == null ? '' : password);
            if (!normalizedServer) {
                return { ok: false, code: 'INVALID_SERVER', message: 'Enter a valid Emby server address.' };
            }
            if (!trimmedUser || !rawPassword) {
                return { ok: false, code: 'AUTH_FAILED', message: 'Enter your Emby username and password.' };
            }
            if (!native || typeof native.authenticate !== 'function') {
                return {
                    ok: false, code: 'UNSUPPORTED',
                    message: 'Direct Emby sign-in is not available on this device.'
                };
            }
            state.status = 'checking';
            state.error = '';
            state.code = '';
            notify();
            var result;
            try {
                result = await Promise.resolve(native.authenticate(normalizedServer, trimmedUser, rawPassword));
            } catch (e) {
                result = {
                    ok: false, code: 'EMBY_UNAVAILABLE',
                    message: 'Could not reach the Emby server. Check the server address and network connection.'
                };
            }
            if (!result || result.ok !== true) {
                var code = result && typeof result.code === 'string' && result.code ? result.code : 'AUTH_FAILED';
                var message = result && typeof result.message === 'string' && result.message
                    ? result.message : 'Emby sign-in failed.';
                if (code === 'CANCELLED') {
                    code = 'EMBY_UNAVAILABLE';
                    message = 'Sign-in was cancelled.';
                }
                state.code = code;
                state.error = message;
                if (!state.session) {
                    state.status = code === 'AUTH_FAILED' || code === 'FORBIDDEN_USER' ? 'signed-out' : 'offline';
                }
                notify();
                return { ok: false, code: code, message: message };
            }
            var info = result.session && typeof result.session === 'object' ? result.session : null;
            if (!info || info.hasSession !== true) {
                try { info = await Promise.resolve(native.loadInfo()); }
                catch (e) { info = null; }
            }
            var storedServer = normalizeBaseUrl(info && info.serverUrl ? info.serverUrl : normalizedServer);
            var storedUser = info && info.userId ? String(info.userId).trim() : '';
            if (!storedServer || !storedUser) {
                state.status = 'signed-out';
                state.code = 'SESSION_SAVE_FAILED';
                state.error = 'The Emby session could not be stored securely on this device.';
                notify();
                return { ok: false, code: state.code, message: state.error };
            }
            state.session = {
                serverUrl: storedServer,
                userId: storedUser,
                userName: String(info.userName || trimmedUser),
                serverId: String(info.serverId || '')
            };
            state.saved = info.saved !== false;
            state.status = 'active';
            state.code = '';
            state.error = state.saved ? '' : 'Secure storage is unavailable; the Emby session is active for this app session only.';
            notify();
            return {
                ok: true,
                status: 'active',
                saved: state.saved,
                session: {
                    serverUrl: state.session.serverUrl,
                    userId: state.session.userId,
                    userName: state.session.userName,
                    serverId: state.session.serverId
                },
                server: result.server && typeof result.server === 'object' ? result.server : null
            };
        }

        async function restore() {
            var info = null;
            try { info = await Promise.resolve(native.loadInfo()); }
            catch (e) { info = null; }
            if (!info || info.hasSession !== true || !normalizeBaseUrl(info.serverUrl) || !info.userId) {
                state.session = null;
                state.status = 'signed-out';
                state.error = '';
                state.code = '';
                notify();
                return snapshot();
            }
            state.session = {
                serverUrl: normalizeBaseUrl(info.serverUrl),
                userId: String(info.userId),
                userName: String(info.userName || ''),
                serverId: String(info.serverId || '')
            };
            state.saved = info.saved !== false;
            await validate();
            return snapshot();
        }

        async function signInFromReceiver(emby) {
            if (!emby || typeof emby !== 'object') {
                return { ok: false, code: 'INVALID_SESSION', message: 'No Emby session was returned.' };
            }
            var serverUrl = normalizeBaseUrl(emby.serverUrl);
            var token = typeof emby.accessToken === 'string' ? emby.accessToken.trim() : '';
            var userId = typeof emby.userId === 'string' ? emby.userId.trim() : '';
            if (!serverUrl || !token || !userId) {
                return { ok: false, code: 'INVALID_SESSION', message: 'The Emby session response is incomplete.' };
            }
            var saveResult = null;
            try {
                saveResult = await Promise.resolve(native.save({
                    serverUrl: serverUrl,
                    accessToken: token,
                    userId: userId,
                    userName: String(emby.userName || ''),
                    serverId: String(emby.serverId || '')
                }));
            } catch (e) {
                saveResult = { hasSession: false, saved: false, error: 'SECURE_STORAGE_ERROR' };
            }
            if (!saveResult || saveResult.hasSession !== true) {
                state.status = 'signed-out';
                state.error = 'The Emby session could not be stored securely on this device.';
                state.code = 'SESSION_SAVE_FAILED';
                notify();
                return { ok: false, code: state.code, message: state.error };
            }
            state.session = {
                serverUrl: serverUrl,
                userId: userId,
                userName: String(emby.userName || ''),
                serverId: String(emby.serverId || '')
            };
            state.saved = saveResult.saved !== false;
            if (!state.saved) {
                state.error = 'Secure storage is unavailable; the Emby session is active for this app session only.';
            }
            await validate();
            return {
                ok: state.status === 'active',
                status: state.status,
                code: state.code || undefined,
                message: state.error || undefined
            };
        }

        async function retry() {
            if (!state.session) return restore();
            await validate();
            return snapshot();
        }

        async function retryRestore() {
            return restore();
        }

        async function signOut() {
            state.session = null;
            state.status = 'signed-out';
            state.error = '';
            state.code = '';
            try { await native.clear(); } catch (e) { /* ignore */ }
            notify();
            return snapshot();
        }

        async function handleUnauthorized() {
            if (state.status !== 'expired') {
                state.status = 'expired';
                state.code = 'AUTH_EXPIRED';
                state.error = 'Your Emby session expired. Sign in again with your Emby account to continue.';
                try { await native.clear(); } catch (e) { /* ignore */ }
                notify();
            }
        }

        async function requestJson(method, path, body) {
            if (!state.session || state.status === 'signed-out') {
                var authError = new Error('Sign in with your Emby account to browse the library.');
                authError.code = 'AUTH_REQUIRED';
                authError.status = 401;
                throw authError;
            }
            var payload = body == null ? null : (typeof body === 'string' ? body : JSON.stringify(body));
            var result;
            try {
                result = await native.request(method, path, payload);
            } catch (e) {
                result = { status: 0, body: '', error: 'NETWORK_ERROR' };
            }
            if (!result || (!result.status && result.error)) {
                var netError = new Error('Cannot reach the Emby server. Check your network connection and retry.');
                netError.code = 'EMBY_UNAVAILABLE';
                netError.status = 0;
                throw netError;
            }
            if (result.status === 401) {
                await handleUnauthorized();
                var expired = new Error(state.error || 'Your Emby session expired.');
                expired.code = 'AUTH_EXPIRED';
                expired.status = 401;
                throw expired;
            }
            if (result.status === 403) {
                var forbidden = new Error('This Emby account cannot access that content.');
                forbidden.code = 'FORBIDDEN';
                forbidden.status = 403;
                throw forbidden;
            }
            if (result.status < 200 || result.status >= 300) {
                var message = '';
                try {
                    var parsedError = typeof result.body === 'string' ? JSON.parse(result.body) : result.body;
                    if (parsedError && typeof parsedError.Message === 'string') message = parsedError.Message;
                } catch (e) { /* non-JSON error body */ }
                var httpError = new Error(message || ('Emby server returned HTTP ' + result.status + '.'));
                httpError.code = 'HTTP_' + result.status;
                httpError.status = result.status;
                throw httpError;
            }
            if (typeof result.body !== 'string') return result.body;
            if (!result.body) return {};
            try { return JSON.parse(result.body); }
            catch (e) {
                var parseError = new Error('The Emby server returned an unreadable response.');
                parseError.code = 'INVALID_RESPONSE';
                parseError.status = result.status;
                throw parseError;
            }
        }

        return {
            restore: restore,
            signInDirect: signInDirect,
            signInFromReceiver: signInFromReceiver,
            retry: retry,
            retryRestore: retryRestore,
            signOut: signOut,
            handleUnauthorized: handleUnauthorized,
            requestJson: requestJson,
            getSnapshot: snapshot,
            status: function () { return state.status; },
            hasSession: function () { return !!state.session; }
        };
    }

    // ---------------------------------------------------------------------
    // Library browsing controller (libraries -> folders/seasons/episodes)
    // ---------------------------------------------------------------------

    function createLibraryController(options) {
        options = options || {};
        var session = options.session;
        var onChange = typeof options.onChange === 'function' ? options.onChange : function () { };
        var random = typeof options.rng === 'function' ? options.rng : Math.random;
        var initialSize = normalizeSize(options.size);
        var initialSort = options.sortMode === 'shuffle' ? 'shuffle' : 'name';
        var state = {
            view: 'libraries', // libraries | browse
            libraries: [],
            librariesLoaded: false,
            selectedLibrary: null,
            path: [],
            items: [],
            total: 0,
            hasMore: false,
            loading: false,
            loadingMore: false,
            error: null,
            size: initialSize,
            sortMode: initialSort, // name | shuffle
            orderVersion: 0
        };
        var shuffledAll = null;
        var listGeneration = 0;
        var itemsGeneration = 0;

        function notify() {
            try { onChange(getState()); } catch (e) { /* ignore render errors */ }
        }

        function getState() {
            return {
                view: state.view,
                libraries: state.libraries.slice(),
                librariesLoaded: state.librariesLoaded,
                selectedLibrary: state.selectedLibrary,
                path: state.path.slice(),
                items: state.items.slice(),
                total: state.total,
                hasMore: state.hasMore,
                loading: state.loading,
                loadingMore: state.loadingMore,
                error: state.error ? { code: state.error.code, message: state.error.message } : null,
                size: state.size,
                sortMode: state.sortMode,
                orderVersion: state.orderVersion,
                session: session.getSnapshot()
            };
        }

        function activeUserId() {
            var snap = session.getSnapshot();
            return snap && snap.status === 'active' && snap.session ? snap.session.userId : '';
        }

        function friendlyError(error, fallback) {
            if (!error) return { code: 'LOAD_FAILED', message: fallback };
            if (error.code === 'EMBY_UNAVAILABLE') {
                return { code: 'EMBY_UNAVAILABLE', message: error.message || 'Cannot reach the Emby server. Check your network connection and retry.' };
            }
            if (error.code === 'HTTP_401' || error.code === 'AUTH_EXPIRED') {
                return { code: 'AUTH_EXPIRED', message: error.message || 'Your Emby session expired. Sign in again.' };
            }
            return { code: error.code || 'LOAD_FAILED', message: error.message || fallback };
        }

        function clearBrowseState() {
            itemsGeneration++;
            shuffledAll = null;
            state.selectedLibrary = null;
            state.path = [];
            state.items = [];
            state.total = 0;
            state.hasMore = false;
            state.loading = false;
            state.loadingMore = false;
            state.error = null;
        }

        async function loadLibraries() {
            state.view = 'libraries';
            clearBrowseState();
            var userId = activeUserId();
            if (!userId) {
                state.loading = false;
                notify();
                return;
            }
            var gen = ++listGeneration;
            state.loading = true;
            state.error = null;
            notify();
            try {
                var body = await session.requestJson('GET', buildLibrariesPath(userId), null);
                if (gen !== listGeneration) return;
                state.libraries = normalizeLibrariesResponse(body);
                state.librariesLoaded = true;
                state.loading = false;
                state.error = null;
                notify();
            } catch (error) {
                if (gen !== listGeneration) return;
                state.loading = false;
                state.librariesLoaded = false;
                if (error && (error.code === 'AUTH_EXPIRED' || error.code === 'AUTH_REQUIRED')) {
                    state.error = null;
                } else {
                    state.error = friendlyError(error, 'Could not load your Emby libraries.');
                }
                notify();
            }
        }

        async function loadItems(append) {
            if (state.sortMode === 'shuffle') {
                if (!append) await loadShuffledCollection(false);
                return;
            }
            shuffledAll = null;
            var userId = activeUserId();
            if (!userId || state.view !== 'browse' || state.path.length === 0) return;
            var node = state.path[state.path.length - 1];
            if (append && (state.loadingMore || !state.hasMore || state.loading)) return;
            var gen;
            if (append) {
                gen = itemsGeneration;
                state.loadingMore = true;
            } else {
                gen = ++itemsGeneration;
                state.loading = true;
                state.loadingMore = false;
                state.error = null;
                state.items = [];
                state.total = 0;
                state.hasMore = false;
                state.orderVersion++;
            }
            notify();
            var startIndex = append ? state.items.length : 0;
            var path = buildItemsPath({
                userId: userId,
                parentId: node.id,
                container: node,
                isLibraryRoot: node.isLibraryRoot === true,
                startIndex: startIndex,
                limit: PAGE_SIZE
            });
            try {
                var body = await session.requestJson('GET', path, null);
                if (gen !== itemsGeneration) return;
                var page = normalizeItemsResponse(body);
                if (append) {
                    var seen = {};
                    for (var i = 0; i < state.items.length; i++) seen[state.items[i].id] = true;
                    for (var j = 0; j < page.items.length; j++) {
                        if (!seen[page.items[j].id]) {
                            state.items.push(page.items[j]);
                            seen[page.items[j].id] = true;
                        }
                    }
                    state.total = Math.max(state.total, page.total, state.items.length);
                } else {
                    state.items = page.items;
                    state.total = page.total;
                }
                state.hasMore = state.items.length < state.total;
                state.loading = false;
                state.loadingMore = false;
                state.error = null;
                notify();
            } catch (error) {
                if (gen !== itemsGeneration) return;
                state.loading = false;
                state.loadingMore = false;
                if (error && (error.code === 'AUTH_EXPIRED' || error.code === 'AUTH_REQUIRED')) {
                    state.error = null;
                } else {
                    state.error = friendlyError(error, 'Could not load items in this library.');
                }
                notify();
            }
        }

        /**
         * Fetch the entire current collection (all server pages) then shuffle it
         * and show the first PAGE_SIZE slice. Works for every Emby container
         * type (Movies, TV Shows/Seasons/Episodes, Music artists/albums/tracks,
         * folders) because it uses the same buildItemsPath hierarchy rules.
         */
        async function loadShuffledCollection(reshuffle) {
            var userId = activeUserId();
            if (!userId || state.view !== 'browse' || state.path.length === 0) return;
            var node = state.path[state.path.length - 1];
            var previousOrder = reshuffle && shuffledAll
                ? shuffledAll.map(function (entry) { return entry.id; })
                : null;
            var gen = ++itemsGeneration;
            state.loading = true;
            state.loadingMore = false;
            state.error = null;
            state.items = [];
            state.total = 0;
            state.hasMore = false;
            state.orderVersion++;
            notify();
            try {
                var all = [];
                var seen = {};
                var startIndex = 0;
                var expectedTotal = 0;
                var pagesFetched = 0;
                while (true) {
                    if (gen !== itemsGeneration) return;
                    var path = buildItemsPath({
                        userId: userId,
                        parentId: node.id,
                        container: node,
                        isLibraryRoot: node.isLibraryRoot === true,
                        startIndex: startIndex,
                        limit: SHUFFLE_FETCH_LIMIT
                    });
                    var body = await session.requestJson('GET', path, null);
                    if (gen !== itemsGeneration) return;
                    var page = normalizeItemsResponse(body);
                    if (page.total > expectedTotal) expectedTotal = page.total;
                    var added = 0;
                    for (var i = 0; i < page.items.length; i++) {
                        var entry = page.items[i];
                        if (seen[entry.id]) continue;
                        seen[entry.id] = true;
                        all.push(entry);
                        added++;
                    }
                    startIndex += page.items.length;
                    pagesFetched++;
                    if (page.items.length === 0 || added === 0) break;
                    if (expectedTotal > 0 && startIndex >= expectedTotal) break;
                    if (expectedTotal === 0 && page.items.length < SHUFFLE_FETCH_LIMIT) break;
                    if (pagesFetched >= 10000) break;
                }
                if (gen !== itemsGeneration) return;
                shuffledAll = shuffleItems(all, random, previousOrder);
                state.total = shuffledAll.length;
                state.items = shuffledAll.slice(0, PAGE_SIZE);
                state.hasMore = state.items.length < state.total;
                state.loading = false;
                state.loadingMore = false;
                state.error = null;
                notify();
            } catch (error) {
                if (gen !== itemsGeneration) return;
                shuffledAll = null;
                state.loading = false;
                state.loadingMore = false;
                state.items = [];
                state.total = 0;
                state.hasMore = false;
                if (error && (error.code === 'AUTH_EXPIRED' || error.code === 'AUTH_REQUIRED')) {
                    state.error = null;
                } else {
                    state.error = friendlyError(error, 'Could not load the full library for shuffle.');
                }
                notify();
            }
        }

        async function setSortMode(mode) {
            var normalized = mode === 'shuffle' ? 'shuffle' : 'name';
            if (state.sortMode === normalized) return state.sortMode;
            state.sortMode = normalized;
            shuffledAll = null;
            if (state.view === 'browse' && state.path.length) {
                await loadItems(false);
            } else {
                notify();
            }
            return state.sortMode;
        }

        /** Reorder the complete stored collection into a fresh random arrangement. */
        async function shuffleAgain() {
            if (state.sortMode !== 'shuffle' || state.view !== 'browse' || state.loading || state.loadingMore) return false;
            if (!shuffledAll) {
                if (state.path.length) { await loadShuffledCollection(false); return true; }
                return false;
            }
            if (shuffledAll.length === 0) return false;
            var previousOrder = shuffledAll.map(function (entry) { return entry.id; });
            shuffledAll = shuffleItems(shuffledAll, random, previousOrder);
            state.items = shuffledAll.slice(0, PAGE_SIZE);
            state.total = shuffledAll.length;
            state.hasMore = state.items.length < state.total;
            state.error = null;
            state.orderVersion++;
            notify();
            return true;
        }

        async function selectLibrary(libraryOrId) {
            var library = typeof libraryOrId === 'string'
                ? state.libraries.find(function (l) { return l.id === libraryOrId; })
                : libraryOrId;
            if (!library) return false;
            listGeneration++;
            state.librariesLoaded = true;
            state.selectedLibrary = library;
            state.view = 'browse';
            state.path = [{
                id: library.id,
                name: library.name,
                type: library.type,
                collectionType: library.collectionType,
                isLibraryRoot: true
            }];
            state.error = null;
            notify();
            await loadItems(false);
            return true;
        }

        async function openItem(item) {
            if (!item) return { action: 'none' };
            if (item.isFolder) {
                state.path.push({
                    id: item.id,
                    name: item.name,
                    type: item.type,
                    collectionType: item.collectionType,
                    isLibraryRoot: false
                });
                notify();
                await loadItems(false);
                return { action: 'navigate', item: item };
            }
            if (item.playable) {
                var index = -1;
                for (var i = 0; i < state.items.length; i++) {
                    if (state.items[i].id === item.id) { index = i; break; }
                }
                return {
                    action: 'play',
                    item: item,
                    queueItemIds: index >= 0 ? buildQueueIds(state.items, index, 20) : [item.id]
                };
            }
            return { action: 'none' };
        }

        async function loadMore() {
            if (state.view !== 'browse' || state.loading || state.loadingMore || !state.hasMore) return;
            if (state.sortMode === 'shuffle') {
                if (!shuffledAll) return;
                var next = shuffledAll.slice(state.items.length, state.items.length + PAGE_SIZE);
                if (next.length === 0) {
                    state.hasMore = false;
                    notify();
                    return;
                }
                state.items = state.items.concat(next);
                state.hasMore = state.items.length < state.total && state.items.length < shuffledAll.length;
                notify();
                return;
            }
            await loadItems(true);
        }

        async function retry() {
            if (session.status() !== 'active') {
                await session.retry();
                var snap = session.getSnapshot();
                if (snap.status === 'active') await onSessionChanged();
                return;
            }
            if (state.view === 'libraries') await loadLibraries();
            else if (state.path.length) await loadItems(false);
            else await loadLibraries();
        }

        async function goBack() {
            if (state.view === 'browse') {
                if (state.path.length > 1) {
                    state.path.pop();
                    state.error = null;
                    notify();
                    await loadItems(false);
                    return 'browsed';
                }
                clearBrowseState();
                listGeneration++;
                state.view = 'libraries';
                notify();
                if (!state.librariesLoaded) await loadLibraries();
                else notify();
                return 'libraries';
            }
            return 'exit';
        }

        function setSize(size) {
            var normalized = normalizeSize(size);
            if (state.size === normalized) return state.size;
            state.size = normalized;
            notify();
            return state.size;
        }

        function open() {
            state.view = 'libraries';
            notify();
            if (session.status() === 'active' && (!state.librariesLoaded || !state.libraries.length) && !state.loading) {
                return loadLibraries();
            }
            return Promise.resolve();
        }

        async function onSessionChanged() {
            var snapshot = session.getSnapshot();
            if (snapshot.status === 'active') {
                if (state.view === 'browse' && state.selectedLibrary && state.path.length) {
                    await loadItems(false);
                } else if (!state.librariesLoaded || !state.libraries.length) {
                    await loadLibraries();
                } else {
                    notify();
                }
            } else {
                // Auth/session loss: cancel in-flight list ownership and show auth state.
                listGeneration++;
                itemsGeneration++;
                state.loading = false;
                state.loadingMore = false;
                notify();
            }
        }

        function forceRefresh() {
            if (state.view === 'browse' && state.path.length) return loadItems(false);
            return loadLibraries();
        }

        return {
            open: open,
            loadLibraries: loadLibraries,
            selectLibrary: selectLibrary,
            openItem: openItem,
            loadMore: loadMore,
            retry: retry,
            goBack: goBack,
            setSize: setSize,
            setSortMode: setSortMode,
            shuffleAgain: shuffleAgain,
            onSessionChanged: onSessionChanged,
            forceRefresh: forceRefresh,
            getState: getState,
            getSize: function () { return state.size; },
            getSortMode: function () { return state.sortMode; }
        };
    }

    var api = {
        PAGE_SIZE: PAGE_SIZE,
        SHUFFLE_FETCH_LIMIT: SHUFFLE_FETCH_LIMIT,
        SORT_MODES: SORT_MODES,
        MAX_COLUMNS: MAX_COLUMNS,
        MAX_VISIBLE_ROWS: MAX_VISIBLE_ROWS,
        DEFAULT_SIZE: DEFAULT_SIZE,
        POTPLAYER_URL: POTPLAYER_URL,
        ARTWORK_SIZES: ARTWORK_SIZES,
        SIZE_ORDER: SIZE_ORDER,
        FIELDS: FIELDS,
        clamp: clamp,
        normalizeSize: normalizeSize,
        normalizeManualServerUrl: normalizeManualServerUrl,
        pickReceiverForServer: pickReceiverForServer,
        normalizeBaseUrl: normalizeBaseUrl,
        buildLibrariesPath: buildLibrariesPath,
        buildUserPath: buildUserPath,
        getDefaultChildType: getDefaultChildType,
        buildItemsPath: buildItemsPath,
        normalizeLibrary: normalizeLibrary,
        normalizeItem: normalizeItem,
        normalizeItemsResponse: normalizeItemsResponse,
        normalizeLibrariesResponse: normalizeLibrariesResponse,
        libraryKind: libraryKind,
        getArtworkCandidates: getArtworkCandidates,
        buildImageProxyUrl: buildImageProxyUrl,
        getAspectRatio: getAspectRatio,
        getContainerAspect: getContainerAspect,
        itemMetaLine: itemMetaLine,
        formatDurationTicks: formatDurationTicks,
        shuffleItems: shuffleItems,
        buildQueueIds: buildQueueIds,
        computeGridMetrics: computeGridMetrics,
        normalizePlayerConfiguration: normalizePlayerConfiguration,
        findPlayer: findPlayer,
        enableBlockReason: enableBlockReason,
        createEmbySessionManager: createEmbySessionManager,
        createLibraryController: createLibraryController
    };

    if (typeof module !== 'undefined' && module.exports) module.exports = api;
    if (root) root.MediaRemoteLibrary = api;
})(typeof window !== 'undefined' ? window : (typeof globalThis !== 'undefined' ? globalThis : this));
