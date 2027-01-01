// The Graph renderer.

(function () {
    "use strict";

    var host = window.chrome && window.chrome.webview ? window.chrome.webview : null;

    var surface = { background: "#0B1622", outline: "#0B1622", nodeLabel: "#FFFFFF", edgeLabel: "#E8F3FF", line: "#FFFFFF" };

    document.body.style.background = surface.background;

    // force-graph mutates graphData inputs, so filters reclone from pristine data.
    // See decision-the-graph-view-receives-data-never-markup.
    var snapshot = { nodes: [], links: [] };
    var authorLegend = [];

    // Each kind of node the snapshot holds, by name: its words, the word on its badge, and its icon as one material every node of that kind shares.
    var kinds = Object.create(null);
    var portraits = Object.create(null);

    // Each tier's metal, by its name: the colours a node and its rim are drawn in.
    var metals = Object.create(null);

    // The authors unchecked in the side bar's legend; the host sends them with every filter.
    var hiddenAuthors = Object.create(null);

    // The kinds and tiers switched off beside the graph. A node with a tier goes by its tier, any other by its kind.
    var switchedOff = Object.create(null);

    // Where the last layout left each node, and whether it has all but come to rest, so a kind switched off and on moves nothing.
    var places = Object.create(null);
    var settled = false;
    var ticks = 0;
    var TICKS_TO_REST = 150;

    var hoveredNodeId = null;
    var authorStrength = Object.create(null);
    var matchHighlight = null;
    var selectedNodeTypes = null;
    var selectedEdgeTypes = null;

    // THE KEYWORD FILTER, AS A MEMBERSHIP SET AND NOTHING ELSE.
    var selectedNodeIds = null;

    // WHICH OF THE REACHED NODES THE KEYWORD ACTUALLY NAMED.
    var selectedMatchIds = null;

    // THE IDS OF THE LINKS CURRENTLY HANDED TO force-graph.
    var drawnLinkIds = Object.create(null);

    var nodeOnlyMode = false;
    var trailMode = false;
    var selectedNodeId = null;

    var graph;

    // DOT SIZE A dot's radius is this at one turn, and grows with its turns to a few times that and no further.
    var NODE_UNIT = 3;
    var MOST_TIMES_SMALLEST = 3;
    var lineStrength = 1;           // how solid the white of every line is, set by how many are drawn
    var LINE_PRESS_ROOM = 2;        // how near a line a press still takes it, since a hairline has no width of its own to press
    var DOT_MAX_PX = 72;            // apparent width a dot stops growing at, so zooming in close never fills the frame with one

    // WebGL can be unavailable even when the WebView2 runtime is present: some virtual machines and remote desktop sessions have no usable GPU context, and three.js throws rather than degrading.
    try {
        graph = ForceGraph3D()(document.getElementById("graph"))
            .backgroundColor(surface.background)
            .showNavInfo(false)
            .nodeRelSize(NODE_UNIT)
            .nodeVal(function (node) { return sizeForNode(node); })
            .nodeColor(function (node) { return colorForNode(node); })
            .nodeOpacity(1)
            .nodeResolution(16)

            // Every line one white hairline, a width of 0, so the metal is what stands out; how often it was walked is the number on it.
            .linkColor(function (link) { return withStrength(surface.line, lineStrength * speakerStrength(link)); })
            .linkOpacity(1)
            .linkWidth(0)
            .linkHoverPrecision(LINE_PRESS_ROOM)

            // A SELF-LOOP HAS TO BE DRAWN AS A LOOP OR IT IS NOT DRAWN AT ALL.
            .linkCurvature(function (link) { return isSelfLoop(link) ? SELF_LOOP_CURVATURE : 0; })
            .linkDirectionalArrowLength(function () { return trailMode ? 2 : 3; })
            .linkDirectionalArrowRelPos(1)
            .linkThreeObjectExtend(true)
            .linkThreeObject(makeLinkLabel)
            .linkPositionUpdate(positionLinkLabel)
            .nodeThreeObjectExtend(true)
            .nodeThreeObject(makeNodeFace)
            .onNodeClick(function (node) {
                selectedNodeId = node.id;
                post({ kind: "nodeSelected", id: node.id });
            })

            // The page around the frame draws the menu, so it is told where in the frame the node was pressed.
            .onNodeRightClick(function (node, event) {
                post({ kind: "nodeMenu", id: node.id, x: event ? event.clientX : 0, y: event ? event.clientY : 0 });
            })

            // Edges are selectable because authorship lives on them.
            .onLinkClick(function (link) {
                selectedNodeId = null;
                post({ kind: "edgeSelected", id: link.id });
            })
            .onNodeHover(showHoverCard)
            .onBackgroundClick(function () {
                selectedNodeId = null;
                post({ kind: "nodeSelected", id: null });
            });
    } catch (error) {
        post({ kind: "renderFailed", message: String(error && error.stack ? error.stack : error) });
        return;
    }

    // LABELS The brief was 3D with labels legible at rest, and billboarded sprites are the part of 3D that reads badly.

    var LABEL_TEXTURE_PX = 96;      // font size the texture is authored at, not the size drawn
    var LABEL_MIN_PX = 11;          // apparent height below which a label stops shrinking
    var LABEL_MAX_PX = 30;          // apparent height above which it stops growing
    var LABEL_MAX_DISTANCE = 900;   // beyond this a label is hidden rather than rendered illegibly
    var LABEL_MAX_CHARS = 28;
    var LABEL_BASE_WORLD_HEIGHT = 6;

    // force-graph builds a self-loop as a cubic bezier of radius 70 * curvature, so this is 17.5 world units across - comfortably clear of a node sphere, which is cbrt(val) * 4 and therefore 4 units at val 1 and 6 at the matched size.
    var SELF_LOOP_CURVATURE = 0.25;

    // EDGE LABELS An unlabelled edge says two things are related and refuses to say how, which is most of what this graph is for: `user -> The Beatles` is a fact only once you can see whether it is `likes` or `plays_in`.

    var EDGE_LABEL_MIN_PX = 13;
    var EDGE_LABEL_MAX_PX = 24;
    var EDGE_LABEL_MAX_DISTANCE = 650;
    var EDGE_LABEL_MAX_CHARS = 22;
    var EDGE_LABEL_BASE_WORLD_HEIGHT = 5;

    // The one text-sprite builder. Everything in the LABELS note above is implemented here once.
    function makeTextSprite(text, style) {
        var canvas = document.createElement("canvas");
        var ctx = canvas.getContext("2d");
        var font = style.weight + " " + LABEL_TEXTURE_PX + "px 'Segoe UI', system-ui, sans-serif";

        ctx.font = font;
        var textWidth = Math.ceil(ctx.measureText(text).width);
        var pad = Math.ceil(LABEL_TEXTURE_PX * 0.35);

        canvas.width = textWidth + pad * 2;
        canvas.height = Math.ceil(LABEL_TEXTURE_PX * 1.5);

        // Resizing the canvas resets the context, so the font has to be set again after.
        ctx = canvas.getContext("2d");
        ctx.font = font;
        ctx.textAlign = "center";
        ctx.textBaseline = "middle";

        var cx = canvas.width / 2;
        var cy = canvas.height / 2;

        ctx.lineJoin = "round";
        ctx.miterLimit = 2;
        ctx.lineWidth = LABEL_TEXTURE_PX * 0.28;
        ctx.strokeStyle = surface.outline;
        ctx.strokeText(text, cx, cy);

        ctx.fillStyle = style.fill;
        ctx.fillText(text, cx, cy);

        var texture = new THREE.CanvasTexture(canvas);
        texture.minFilter = THREE.LinearFilter;
        texture.magFilter = THREE.LinearFilter;
        texture.generateMipmaps = false;

        var material = new THREE.SpriteMaterial({
            map: texture,
            transparent: true,
            depthTest: false,
            depthWrite: false
        });

        var sprite = new THREE.Sprite(material);
        sprite.renderOrder = style.renderOrder;
        sprite.userData.aspect = canvas.width / canvas.height;
        sprite.userData.isEveLabel = true;

        // Carried on the sprite rather than closed over, because tickLabels walks the scene and meets these as anonymous objects.
        sprite.userData.baseWorldHeight = style.baseWorldHeight;
        sprite.userData.minPx = style.minPx;
        sprite.userData.maxPx = style.maxPx;
        sprite.userData.maxDistance = style.maxDistance;
        sprite.userData.declutter = style.declutter === true;

        applyLabelScale(sprite, style.baseWorldHeight);
        return sprite;
    }

    // The word for what a node is, as a pill inside a pill is drawn everywhere else: light, black words, the thinnest black line around it.
    var BADGE_SHARE = 0.72;         // of its label's height
    var BADGE_MIN_PX = 14;          // apparent height below which its word is not readable, so it is not drawn

    function badgeMaterial(word) {
        var canvas = document.createElement("canvas");
        var ctx = canvas.getContext("2d");
        var font = "400 64px 'Segoe UI', system-ui, sans-serif";
        ctx.font = font;
        canvas.width = Math.ceil(ctx.measureText(word).width) + 48;
        canvas.height = 96;
        ctx = canvas.getContext("2d");
        ctx.beginPath();
        ctx.roundRect(3, 3, canvas.width - 6, canvas.height - 6, 24);
        ctx.fillStyle = "#F6F8FA";
        ctx.fill();
        ctx.lineWidth = 3;
        ctx.strokeStyle = "#000000";
        ctx.stroke();
        ctx.font = font;
        ctx.textAlign = "center";
        ctx.textBaseline = "middle";
        ctx.fillStyle = "#000000";
        ctx.fillText(word, canvas.width / 2, canvas.height / 2 + 2);
        var texture = new THREE.CanvasTexture(canvas);
        texture.colorSpace = THREE.SRGBColorSpace;
        var material = new THREE.SpriteMaterial({ map: texture, transparent: true, depthTest: false, depthWrite: false });
        material.userData.aspect = canvas.width / canvas.height;
        material.userData.word = word;
        return material;
    }

    // One picture for each word, shared by every node that wears it, and kept from one reading of the graph to the next.
    var badges = Object.create(null);
    function badgeOf(word) {
        return badges[word] || (badges[word] = badgeMaterial(word));
    }

    function makeLabel(node) {
        var sprite = makeTextSprite(withCount(truncate(node.label || node.id, LABEL_MAX_CHARS), node.count), {
            weight: "600",
            fill: surface.nodeLabel,
            renderOrder: 10,
            baseWorldHeight: LABEL_BASE_WORLD_HEIGHT,
            minPx: LABEL_MIN_PX,
            maxPx: LABEL_MAX_PX,
            maxDistance: LABEL_MAX_DISTANCE,
            declutter: true
        });
        sprite.userData.node = node;
        if (isMatched(node)) sprite.renderOrder = 12;

        // Above the dot however large it is, so the name never covers the icon.
        sprite.position.set(0, dotRadius(node) + 3, 0);
        return sprite;
    }

    // NODE ICONS What a node is, drawn on its dot and held to the side facing the camera, so it reads from any angle.
    var ICON_MIN_PX = 12;           // apparent width below which an icon is a smudge and only the dot is drawn
    var ICON_MAX_DISTANCE = LABEL_MAX_DISTANCE;
    var ICON_SHARE = 0.5;           // of the dot's width, so the dot is what is seen, with its speaker's colour, and the icon is a mark on it
    var METAL_SHARE = 1.02;         // a metal face covers its dot, which stands in for it where the face is too small to draw
    var MATCHED_METAL_SHARE = 0.8;  // of a dot a search named, so the match's colour is a rim around the metal
    var FAINTEST_METAL = 0.4;
    var STRENGTH_STEPS = 8;         // how many shades of faint the faces share, so each is one material and not one a node
    var DOT_ROOM_MIN_PX = 14;       // apparent width from which an edge's words keep off a dot

    var PORTRAIT_SHARE = 2;         // a face wider than its dot, since it is what the eye looks for

    function readKinds(list) {
        var read = Object.create(null);
        (list || []).forEach(function (kind) {
            var faces = Object.create(null);
            if (kind.onMetal) Object.keys(kind.metals || {}).forEach(function (tier) { faces[tier] = pictureMaterials(kind.metals[tier], STRENGTH_STEPS); });
            read[kind.name] = { words: kind.words, counted: kind.counted !== false, material: pictureMaterials(kind.svg, 1)[0], faces: faces, badge: kind.badge };
        });
        return read;
    }

    // One picture as a material for each step of strength, the last of them solid, all sharing the one texture.
    function pictureMaterials(svg, steps) {
        var texture = new THREE.Texture();
        texture.minFilter = THREE.LinearMipmapLinearFilter;
        // The graph's own three.js writes sRGB, so the picture says it is sRGB too or it is washed out.
        if ("colorSpace" in texture) texture.colorSpace = THREE.SRGBColorSpace; else texture.encoding = THREE.sRGBEncoding;
        var materials = [];
        // Hidden until its picture is in, or every dot opens as a black square.
        for (var step = 1; step <= steps; step++)
            materials.push(new THREE.SpriteMaterial({ map: texture, transparent: true, depthWrite: false, visible: false, opacity: step / steps }));
        var image = new Image();
        image.onload = function () { texture.image = image; texture.needsUpdate = true; materials.forEach(function (material) { material.visible = true; }); };
        image.src = "data:image/svg+xml;charset=utf-8," + encodeURIComponent(svg);
        return materials;
    }

    function readMetals(list) {
        var read = Object.create(null);
        (list || []).forEach(function (metal) { read[metal.tier] = { color: metal.color, light: metal.light, dark: metal.dark }; });
        return read;
    }

    // The metal face of a node, as solid as the node is; nothing for a node that keeps the plain icon.
    function faceOf(node, kind) {
        var faces = kind && kind.faces[node.tier];
        return faces ? faces[Math.max(0, Math.min(STRENGTH_STEPS, Math.ceil(metalStrength(node) * STRENGTH_STEPS)) - 1)] : null;
    }

    // A metal said once is never so faint that it can't be told from another, and one a search named is solid, or its red rim shows through it.
    function metalStrength(node) {
        return isMatched(node) ? 1 : FAINTEST_METAL + (1 - FAINTEST_METAL) * strengthFor(node);
    }

    // The person's own pictures, each a circle by its node, rimmed in its tier's metal or in white where it has none.
    function readPortraits(pictures, nodes) {
        var tiers = Object.create(null);
        nodes.forEach(function (node) { tiers[node.id] = node.tier; });
        var read = Object.create(null);
        Object.keys(pictures || {}).forEach(function (id) {
            // Only a picture carried in the message itself; the frame fetches nothing.
            if (String(pictures[id]).indexOf("data:image/jpeg;base64,") !== 0) return;
            var canvas = document.createElement("canvas");
            canvas.width = canvas.height = 256;
            var texture = new THREE.CanvasTexture(canvas);
            texture.colorSpace = THREE.SRGBColorSpace;
            var material = new THREE.SpriteMaterial({ map: texture, transparent: true, depthWrite: false, visible: false });
            var image = new Image();
            image.onload = function () {
                var ctx = canvas.getContext("2d");
                ctx.beginPath();
                ctx.arc(128, 128, 120, 0, 2 * Math.PI);
                ctx.save();
                ctx.clip();
                ctx.drawImage(image, 0, 0, 256, 256);
                ctx.restore();
                var metal = metals[tiers[id]], rim = "#FFFFFF";
                if (metal) {
                    rim = ctx.createLinearGradient(40, 20, 216, 236);
                    rim.addColorStop(0, metal.light);
                    rim.addColorStop(0.45, metal.color);
                    rim.addColorStop(1, metal.dark);
                }
                ctx.lineWidth = metal ? 16 : 10;
                ctx.strokeStyle = rim;
                ctx.stroke();
                texture.needsUpdate = true;
                material.visible = true;
            };
            image.src = pictures[id];
            read[id] = material;
        });
        return read;
    }

    function dotRadius(node) {
        return Math.cbrt(Math.max(sizeForNode(node), 1)) * NODE_UNIT;
    }

    function makeNodeFace(node) {
        var label = makeLabel(node);
        var kind = kinds[node.kind];
        var portrait = portraits[node.id];
        if (!kind && !portrait) return label;

        // What it is, its type where it has one; the tier it stands in is said by its metal, which the side bar names.
        var word = kind && (node.badge || kind.badge);
        var badge = word ? new THREE.Sprite(badgeOf(word)) : null;
        if (badge) {
            badge.renderOrder = label.renderOrder;
            badge.visible = false;
            label.userData.badge = badge;
        }

        var metal = portrait ? null : faceOf(node, kind);
        var icon = new THREE.Sprite(portrait || metal || kind.material);
        icon.renderOrder = 5;
        icon.userData.isEveIcon = true;
        icon.userData.radius = dotRadius(node);
        icon.userData.width = icon.userData.radius * 2 * (portrait ? PORTRAIT_SHARE : metal ? (isMatched(node) ? MATCHED_METAL_SHARE : METAL_SHARE) : ICON_SHARE);
        icon.scale.setScalar(icon.userData.width);
        if (portrait) label.position.y = icon.userData.width / 2 + 3;

        var face = new THREE.Group();
        // force-graph draws its links as a group ordered 10, over whatever comes before it.
        face.renderOrder = 11;
        face.add(icon);
        face.add(label);
        if (badge) {
            badge.position.copy(label.position);
            face.add(badge);
        }
        return face;
    }

    // Set on the dot's near side each frame, since a sprite at its centre is inside it.
    function placeIcon(icon, camera, dot, perWorldUnitAtOne, held) {
        icon.parent.getWorldPosition(dot);
        var x = camera.position.x - dot.x, y = camera.position.y - dot.y, z = camera.position.z - dot.z;
        var distance = Math.sqrt(x * x + y * y + z * z);
        var radius = icon.userData.radius;
        var shrink = held[icon.parent.uuid] || 1;
        // A sprite faces the camera's plane and not the camera, so a dot to the side needs it further out or the dot cuts through it.
        var axes = camera.matrixWorld.elements;
        var straightness = (x * axes[8] + y * axes[9] + z * axes[10]) / distance;
        icon.visible = distance > radius * shrink && distance < ICON_MAX_DISTANCE && straightness > 0.3
            && icon.userData.width * shrink * perWorldUnitAtOne / distance >= ICON_MIN_PX;
        var out = radius * 1.03 / straightness / distance;
        if (icon.visible) icon.position.set(x * out, y * out, z * out);
    }

    // An edge with no type draws no label rather than an empty box or the word "related".
    function makeLinkLabel(link) {
        var text = truncate(String(link.type || ""), EDGE_LABEL_MAX_CHARS);
        if (!text) return null;
        text = withCount(text, link.count);

        var sprite = makeTextSprite(text, {
            weight: "600",
            fill: surface.edgeLabel,
            renderOrder: 9,
            baseWorldHeight: EDGE_LABEL_BASE_WORLD_HEIGHT,
            minPx: EDGE_LABEL_MIN_PX,
            maxPx: EDGE_LABEL_MAX_PX,
            maxDistance: EDGE_LABEL_MAX_DISTANCE,

            declutter: true
        });

        // The id the tick checks against the drawn set.
        sprite.userData.linkId = link.id;
        return sprite;
    }

    // Edge label sprites live under the link's own group, so force-graph hands them their position every frame and this is where the point along the edge is chosen.
    function positionLinkLabel(sprite, coords, link) {
        if (!sprite) return;

        if (link && link.__curve) {
            var point = link.__curve.getPoint(0.5);
            sprite.position.set(point.x, point.y, point.z);
            return;
        }

        if (!coords || !coords.start || !coords.end) return;

        sprite.position.set(
            (coords.start.x + coords.end.x) / 2,
            (coords.start.y + coords.end.y) / 2,
            (coords.start.z + coords.end.z) / 2
        );
    }

    function applyLabelScale(sprite, worldHeight) {
        sprite.scale.set(worldHeight * sprite.userData.aspect, worldHeight, 1);
    }

    // Holds each dot, with what is drawn on it, to its largest apparent width; the shrink made of it, by what carries its icon and label. Where each
    // stands on the screen goes in dots.
    function holdDots(camera, perWorldUnitAtOne, position, dots) {
        var held = Object.create(null);
        graph.graphData().nodes.forEach(function (node) {
            var drawn = node.__threeObj;
            if (!drawn) return;
            drawn.getWorldPosition(position);
            var across = dotRadius(node) * 2 * (portraits[node.id] ? PORTRAIT_SHARE : 1) * perWorldUnitAtOne / Math.max(camera.position.distanceTo(position), 0.001);
            var shrink = Math.min(1, DOT_MAX_PX / across);
            if (drawn.scale.x !== shrink) drawn.scale.setScalar(shrink);
            drawn.children.forEach(function (child) { held[child.uuid] = shrink; });
            position.project(camera);
            dots.push({ x: position.x, y: position.y, behind: position.z > 1, px: across * shrink });
        });
        return held;
    }

    // Clamps apparent size rather than world size.
    function tickLabels() {
        var camera = graph.camera();
        var renderer = graph.renderer();

        if (!camera || !renderer || !camera.isPerspectiveCamera) return;

        var viewportHeight = renderer.domElement.clientHeight || renderer.domElement.height;
        var viewportWidth = renderer.domElement.clientWidth || renderer.domElement.width;
        if (!viewportHeight || !viewportWidth) return;

        var tanHalfFov = Math.tan((camera.fov * Math.PI / 180) / 2);
        var worldPosition = new THREE.Vector3();
        var candidates = [];
        var dots = [];
        var held = holdDots(camera, viewportHeight / (2 * tanHalfFov), worldPosition, dots);

        graph.scene().traverse(function (object) {
            if (object.userData && object.userData.isEveIcon) {
                placeIcon(object, camera, worldPosition, viewportHeight / (2 * tanHalfFov), held);
                return;
            }

            if (!object.userData || !object.userData.isEveLabel) return;

            // A FILTERED-OUT EDGE DRAWS NOTHING, INCLUDING ITS LABEL.
            if (object.userData.linkId !== undefined && drawnLinkIds[object.userData.linkId] !== true) {
                object.visible = false;
                return;
            }

            object.getWorldPosition(worldPosition);
            var distance = camera.position.distanceTo(worldPosition);

            var node = object.userData.node;
            var hovered = !!node && node.id === hoveredNodeId;
            if (object.userData.badge) object.userData.badge.visible = false;

            if (distance > object.userData.maxDistance && !hovered) {
                object.visible = false;
                return;
            }

            object.visible = true;

            var perWorldUnitPx = viewportHeight / (2 * distance * tanHalfFov);
            var naturalPx = object.userData.baseWorldHeight * perWorldUnitPx;
            var targetPx = Math.min(object.userData.maxPx, Math.max(object.userData.minPx, naturalPx));

            // The label is held to its own apparent size, so it takes back what holding its dot took from it.
            var shrink = node ? held[object.uuid] || held[object.parent.uuid] || 1 : 1;
            applyLabelScale(object, targetPx / perWorldUnitPx / shrink);

            // Sized first, culled second.
            if (object.userData.declutter) {
                candidates.push({
                    sprite: object,
                    distance: distance,
                    rank: hovered ? Infinity : node ? (isMatched(node) ? 1e9 : 0) + (node.count || 1) : 0,
                    hovered: hovered,
                    worldPerPx: 1 / perWorldUnitPx / shrink,
                    px: targetPx,
                    position: worldPosition.clone()
                });
            }
        });

        declutterLabels(candidates, camera, viewportWidth, viewportHeight, dots);
    }

    // A NAME IS DRAWN ONLY WHERE IT HAS ROOM: the node under the pointer, then what a search named, then the most said, then the edges, nearest first.
    // The rest come with a hover or nearer in.
    function declutterLabels(candidates, camera, viewportWidth, viewportHeight, dots) {
        if (candidates.length === 0) return;

        candidates.sort(function (a, b) { return a.rank === b.rank ? a.distance - b.distance : b.rank - a.rank; });

        var kept = [];
        var ndc = new THREE.Vector3();

        for (var i = 0; i < candidates.length; i++) {
            var candidate = candidates[i];

            // The names are placed, so the edges' words keep off the dots as well as off the names.
            if (dots && candidate.rank === 0) {
                dots.forEach(function (dot) {
                    if (dot.behind || dot.px < DOT_ROOM_MIN_PX) return;
                    var x = (dot.x * 0.5 + 0.5) * viewportWidth, y = (-dot.y * 0.5 + 0.5) * viewportHeight, half = dot.px * 0.4;
                    kept.push({ left: x - half, right: x + half, top: y - half, bottom: y + half });
                });
                dots = null;
            }
            ndc.copy(candidate.position).project(camera);

            // Behind the camera. project() still returns a point for these and it lands somewhere
            // plausible on screen, so without this a label behind you blocks one in front.
            if (ndc.z > 1) {
                candidate.sprite.visible = false;
                continue;
            }

            var halfWidth = (candidate.px * candidate.sprite.userData.aspect) / 2;
            var halfHeight = candidate.px / 2;
            var centerX = (ndc.x * 0.5 + 0.5) * viewportWidth;
            var centerY = (-ndc.y * 0.5 + 0.5) * viewportHeight;

            var rect = {
                left: centerX - halfWidth,
                right: centerX + halfWidth,
                top: centerY - halfHeight,
                bottom: centerY + halfHeight
            };

            if (rect.right < 0 || rect.left > viewportWidth || rect.bottom < 0 || rect.top > viewportHeight) continue;

            if (!candidate.hovered && isBlocked(rect, kept)) {
                candidate.sprite.visible = false;
                continue;
            }
            kept.push(rect);
            if (candidate.sprite.userData.badge) placeBadge(candidate.sprite.userData.badge, candidate, rect, kept);
        }
    }

    function isBlocked(rect, kept) {
        return kept.some(function (other) {
            return rect.left < other.right && rect.right > other.left && rect.top < other.bottom && rect.bottom > other.top;
        });
    }

    // Beside its label, where its word can be read and has room, and always on the node under the pointer.
    function placeBadge(badge, candidate, rect, kept) {
        var px = candidate.px * BADGE_SHARE;
        if (px < BADGE_MIN_PX && !candidate.hovered) return;
        px = Math.max(px, BADGE_MIN_PX);

        var width = px * badge.material.userData.aspect;
        var middle = (rect.top + rect.bottom) / 2;
        var beside = { left: rect.right, right: rect.right + width, top: middle - px / 2, bottom: middle + px / 2 };
        if (!candidate.hovered && isBlocked({ left: beside.left + 1, right: beside.right, top: beside.top, bottom: beside.bottom }, kept)) return;

        kept.push(beside);
        badge.scale.set(width * candidate.worldPerPx, px * candidate.worldPerPx, 1);
        // Held to the label's own point and moved along the screen from it, so it stays beside the label from every angle.
        badge.center.set(-(rect.right - rect.left) / 2 / width, 0.5);
        badge.visible = true;
    }

    // Driven from the render loop rather than the physics loop: onEngineTick stops firing once the
    // layout settles, and "at rest" is exactly the state the labels have to be legible in.
    (function labelLoop() {
        requestAnimationFrame(labelLoop);
        tickLabels();
    })();

    // VIEW: FIT AND ZOOM

    var ZOOM_STEP = 1.4;
    var ZOOM_ANIMATION_MS = 200;
    var FIT_ANIMATION_MS = 400;
    var FIT_PADDING_PX = 48;
    var SETTLE_FIT_INTERVAL_MS = 500;

    var reduceMotion = window.matchMedia && window.matchMedia("(prefers-reduced-motion: reduce)").matches;

    // A single fit taken while the layout is still spreading frames the early, compact cluster and leaves the settled graph overflowing the view.
    var settleFitActive = false;
    var lastSettleFitAt = 0;

    // The distance the last zoom step is heading for, so a quick double press zooms twice rather than once from mid-flight.
    var zoomDestination = null;

    function animationMs(ms) {
        return reduceMotion ? 0 : ms;
    }

    function startSettleFit() {
        settleFitActive = true;
        lastSettleFitAt = performance.now();
        zoomDestination = null;
    }

    graph
        .onEngineTick(function () {
            ticks += 1;
            settled = settled || ticks >= TICKS_TO_REST;
            if (!settleFitActive) return;
            var now = performance.now();
            if (now - lastSettleFitAt < SETTLE_FIT_INTERVAL_MS) return;
            lastSettleFitAt = now;
            fitToView(SETTLE_FIT_INTERVAL_MS);
        })
        .onEngineStop(function () {
            settled = true;
            if (!settleFitActive) return;
            settleFitActive = false;
            fitToView(FIT_ANIMATION_MS);
        });

    // Whatever the user does to the view ends the follow, so the layout settling never pulls the camera back from where they put it.
    var viewControls = graph.controls();
    if (viewControls && viewControls.addEventListener) {
        viewControls.addEventListener("start", function () {
            settleFitActive = false;
            zoomDestination = null;
        });
    }

    function distanceLimits() {
        var controls = graph.controls();
        var min = controls && typeof controls.minDistance === "number" ? controls.minDistance : 0.1;
        var max = controls && typeof controls.maxDistance === "number" && isFinite(controls.maxDistance) ? controls.maxDistance : 50000;
        return { min: min, max: max };
    }

    function clampDistance(distance) {
        var limits = distanceLimits();
        return Math.min(limits.max, Math.max(limits.min, distance));
    }

    function viewTarget() {
        var controls = graph.controls();
        var target = controls && controls.target ? controls.target : { x: 0, y: 0, z: 0 };
        return { x: target.x, y: target.y, z: target.z };
    }

    // Plain objects rather than Vector3, because the camera belongs to the bundled copy of three.js and not to the global one.
    function viewDirection(target) {
        var position = graph.camera().position;
        var dx = position.x - target.x;
        var dy = position.y - target.y;
        var dz = position.z - target.z;
        var length = Math.sqrt(dx * dx + dy * dy + dz * dz);
        if (length < 1e-6) return { x: 0, y: 0, z: 1, length: 0 };
        return { x: dx / length, y: dy / length, z: dz / length, length: length };
    }

    function moveCamera(target, direction, distance, ms) {
        graph.cameraPosition(
            {
                x: target.x + direction.x * distance,
                y: target.y + direction.y * distance,
                z: target.z + direction.z * distance
            },
            target,
            animationMs(ms));
    }

    // About the centre of the canvas, which is the point the trackball orbits, and inside the same limits the wheel is held to.
    function zoomBy(factor) {
        settleFitActive = false;

        var target = viewTarget();
        var direction = viewDirection(target);
        if (direction.length === 0) return;

        var now = performance.now();
        var from = zoomDestination && now < zoomDestination.until ? zoomDestination.distance : direction.length;
        var distance = clampDistance(from * factor);

        zoomDestination = { distance: distance, until: now + ZOOM_ANIMATION_MS };
        moveCamera(target, direction, distance, ZOOM_ANIMATION_MS);
    }

    // Frames every drawn node from the current viewing angle, centred on the nodes rather than the origin, so a keyword's subset is framed too.
    // Each node is projected onto the camera's own axes, because a bounding sphere around a 3D box leaves most of the view empty and pushes labels past their cutoff.
    function fitToView(ms) {
        var nodes = graph.graphData().nodes.filter(function (node) {
            return isFinite(node.x) && isFinite(node.y) && isFinite(node.z);
        });
        if (nodes.length === 0) return;

        var origin = { x: 0, y: 0, z: 0 };
        nodes.forEach(function (node) { origin.x += node.x; origin.y += node.y; origin.z += node.z; });
        origin.x /= nodes.length;
        origin.y /= nodes.length;
        origin.z /= nodes.length;

        var camera = graph.camera();
        camera.updateMatrixWorld();
        var axes = camera.matrixWorld.elements;
        var right = { x: axes[0], y: axes[1], z: axes[2] };
        var up = { x: axes[4], y: axes[5], z: axes[6] };
        var direction = viewDirection(viewTarget());

        var projected = nodes.map(function (node) {
            var v = { x: node.x - origin.x, y: node.y - origin.y, z: node.z - origin.z };
            return {
                across: dot(v, right),
                upward: dot(v, up),
                toward: dot(v, direction),
                margin: dotRadius(node) + 4
            };
        });

        var acrossMid = midpoint(projected.map(function (p) { return p.across; }));
        var upwardMid = midpoint(projected.map(function (p) { return p.upward; }));

        var centre = {
            x: origin.x + right.x * acrossMid + up.x * upwardMid,
            y: origin.y + right.y * acrossMid + up.y * upwardMid,
            z: origin.z + right.z * acrossMid + up.z * upwardMid
        };

        var element = graph.renderer().domElement;
        var height = element.clientHeight || window.innerHeight;
        var width = element.clientWidth || window.innerWidth;

        var tanVertical = Math.tan((camera.fov * Math.PI / 180) / 2) * Math.max(0.3, 1 - (2 * FIT_PADDING_PX) / height);
        var tanHorizontal = Math.tan((camera.fov * Math.PI / 180) / 2) * (width / height) * Math.max(0.3, 1 - (2 * FIT_PADDING_PX) / width);

        var distance = 0;
        projected.forEach(function (p) {
            distance = Math.max(
                distance,
                p.toward + (Math.abs(p.across - acrossMid) + p.margin) / tanHorizontal,
                p.toward + (Math.abs(p.upward - upwardMid) + p.margin) / tanVertical);
        });

        zoomDestination = null;
        moveCamera(centre, direction, clampDistance(distance), ms);
    }

    function dot(a, b) {
        return a.x * b.x + a.y * b.y + a.z * b.z;
    }

    function midpoint(values) {
        return (Math.min.apply(Math, values) + Math.max.apply(Math, values)) / 2;
    }

    document.getElementById("zoom-in").addEventListener("click", function () { zoomBy(1 / ZOOM_STEP); });
    document.getElementById("zoom-out").addEventListener("click", function () { zoomBy(ZOOM_STEP); });
    document.getElementById("zoom-fit").addEventListener("click", function () {
        settleFitActive = false;
        fitToView(FIT_ANIMATION_MS);
    });

    // FILTERING

    // A node or trail said by each speaker shows while either is ticked; Both has no box of its own.
    function authorHidden(author) {
        var key = lower(author);
        if (key === "both") return hiddenAuthors.user === true && hiddenAuthors.eve === true;
        return hiddenAuthors[key] === true;
    }

    // A search that leaves few nodes is laid out flat with room between every two, what it named in the middle, so the lines can be followed.
    var FEW_NODES = 80;
    var ROOM_BETWEEN = 26;
    var laidOutFew = false;

    // Pushes apart every two nodes nearer than their own widths and the room for a name between them; only for few nodes, since it compares them all.
    function roomForce() {
        var nodes = [];
        function force(alpha) {
            if (!laidOutFew) return;
            // Drawn toward the middle too, or what no line joins drifts off and everything is framed small.
            nodes.forEach(function (node) { node.vx -= node.x * 0.12 * alpha; node.vy -= node.y * 0.12 * alpha; });
            for (var i = 0; i < nodes.length; i++)
                for (var j = i + 1; j < nodes.length; j++) {
                    var a = nodes[i], b = nodes[j];
                    var x = b.x - a.x || 0.01, y = b.y - a.y || 0.01, apart = Math.sqrt(x * x + y * y);
                    var least = dotRadius(a) + dotRadius(b) + ROOM_BETWEEN;
                    if (apart >= least) continue;
                    var push = (least - apart) / apart / 2;
                    a.x -= x * push; a.y -= y * push;
                    b.x += x * push; b.y += y * push;
                }
        }
        force.initialize = function (given) { nodes = given; };
        return force;
    }
    graph.d3Force("room", roomForce());
    graph.d3Force("link").distance(function (link) {
        return laidOutFew ? dotRadius(link.source) + dotRadius(link.target) + ROOM_BETWEEN * 1.5 : 30;
    });

    // The node as force-graph is given it: where it was when only what is shown changed, held there once the layout had come to rest.
    function placed(node, stay, middle) {
        var drawn = Object.assign({}, node);
        var place = stay ? places[node.id] : null;
        if (place) Object.assign(drawn, settled ? { fx: place.x, fy: place.y, fz: place.z } : {}, place);
        if (laidOutFew) { drawn.z = 0; drawn.fz = 0; }
        if (node.id === middle) drawn.x = drawn.y = drawn.fx = drawn.fy = 0;
        return drawn;
    }

    function apply(stay) {
        if (stay) graph.graphData().nodes.forEach(function (node) {
            if (isFinite(node.x) && isFinite(node.y) && isFinite(node.z)) places[node.id] = { x: node.x, y: node.y, z: node.z };
        });

        var nodes = snapshot.nodes.filter(function (node) {
            // Membership first.
            if (selectedNodeIds !== null && selectedNodeIds[node.id] !== true) return false;
            if (authorHidden(node.author)) return false;
            if (switchedOff[node.tier || node.kind] === true) return false;

            return nodeOnlyMode || selectedNodeTypes === null || selectedNodeTypes.indexOf(lower(node.type)) !== -1;
        });

        var present = Object.create(null);
        nodes.forEach(function (node) { present[node.id] = true; });

        var links = !nodeOnlyMode || trailMode ? snapshot.links.filter(function (link) {
            if (selectedEdgeTypes !== null && selectedEdgeTypes.indexOf(lower(link.type)) === -1) return false;
            if (authorHidden(link.author)) return false;

            // An edge to a filtered-out node is dropped rather than drawn to a phantom. force-graph
            // throws on a link whose endpoint id is not in the node array.
            return present[link.source] === true && present[link.target] === true;
        }) : [];

        // Rebuilt here rather than anywhere else, because here is the only place that knows what was drawn.
        drawnLinkIds = Object.create(null);
        links.forEach(function (link) { drawnLinkIds[link.id] = true; });

        // Fainter the more there are, or thousands of white lines cover the metal.
        lineStrength = Math.min(0.7, Math.max(0.15, 12 / Math.sqrt(links.length || 1)));

        if (!stay) {
            laidOutFew = selectedNodeIds !== null && nodes.length <= FEW_NODES;
            var charge = graph.d3Force("charge");
            if (charge) charge.strength(laidOutFew ? -60 : -30);
            if (laidOutFew) faceTheLayout();
        }
        // The most said of what a search named.
        var middle = laidOutFew ? (nodes.filter(isMatched).sort(function (a, b) { return (b.count || 0) - (a.count || 0); })[0] || {}).id : undefined;

        // Cloned, because graphData mutates what it is given. See the note on `snapshot`.
        graph.graphData({
            nodes: nodes.map(function (node) { return placed(node, stay, middle); }),
            links: links.map(function (link) { return Object.assign({}, link); })
        });
        settled = settled && stay === true;
        if (!settled) ticks = 0;
    }

    // Looked at straight on, since a flat layout seen from its side is a line.
    function faceTheLayout() {
        var camera = graph.camera();
        camera.up.set(0, 1, 0);
        graph.cameraPosition({ x: 0, y: 0, z: Math.max(200, camera.position.length()) }, { x: 0, y: 0, z: 0 }, 0);
    }

    function switchOff(names) {
        var before = Object.keys(switchedOff).sort().join();
        switchedOff = Object.create(null);
        (Array.isArray(names) ? names : []).forEach(function (name) { switchedOff[name] = true; });
        return Object.keys(switchedOff).sort().join() !== before;
    }

    // Hover is smaller than the click rail and writes model-authored strings as textContent.
    // See decision-the-graph-view-receives-data-never-markup.

    var hoverCard = document.getElementById("hover");
    var hoverX = 0;
    var hoverY = 0;

    // Tracked continuously rather than read from the hover event, because onNodeHover fires when the node under the cursor CHANGES.
    window.addEventListener("pointermove", function (event) {
        hoverX = event.clientX;
        hoverY = event.clientY;

        if (hoverCard.style.display === "block") placeHoverCard();
    });

    function showHoverCard(node) {
        hoveredNodeId = node ? node.id : null;
        if (!node) {
            hoverCard.style.display = "none";
            return;
        }

        while (hoverCard.firstChild) hoverCard.removeChild(hoverCard.firstChild);

        hoverCard.appendChild(line("name", node.label || node.id));
        if ((node.saidAs || []).length) hoverCard.appendChild(line("meta", "said as " + node.saidAs.join(", ")));

        var occurrences = typeof node.occurrenceCount === "number" ? node.occurrenceCount : 0;
        var kind = kinds[node.kind];
        var said = kind && !kind.counted ? "" : " - seen " + occurrences + (occurrences === 1 ? " time" : " times");
        hoverCard.appendChild(line("meta", (kind ? kind.words : node.type || "unknown") + said));
        if (node.tier) hoverCard.appendChild(line("meta", node.tier));

        var attributes = node.attributes || {};
        var keys = Object.keys(attributes).sort();

        if (keys.length === 0) {
            hoverCard.appendChild(line("meta", "no attributes"));
        } else {
            keys.forEach(function (key) {
                var row = document.createElement("span");
                row.className = "attr";

                var name = document.createElement("span");
                name.className = "key";
                name.textContent = key + ": ";
                row.appendChild(name);

                // Truncated here rather than by CSS: a single attribute holding a paragraph would otherwise produce a card taller than the window, and the rail is where the whole value can be read.
                row.appendChild(document.createTextNode(truncate(String(attributes[key]), 160)));
                hoverCard.appendChild(row);
            });
        }

        hoverCard.style.display = "block";
        placeHoverCard();
    }

    function line(className, text) {
        var element = document.createElement("span");
        element.className = className;
        element.textContent = text;
        return element;
    }

    // Flipped rather than clamped near an edge.
    function placeHoverCard() {
        var margin = 14;
        var width = hoverCard.offsetWidth;
        var height = hoverCard.offsetHeight;

        var left = hoverX + margin;
        if (left + width > window.innerWidth) left = Math.max(0, hoverX - margin - width);

        var top = hoverY + margin;
        if (top + height > window.innerHeight) top = Math.max(0, hoverY - margin - height);

        hoverCard.style.left = left + "px";
        hoverCard.style.top = top + "px";
    }

    function completeEndpoints(data) {
        var nodes = data.nodes.slice();
        var present = Object.create(null);
        nodes.forEach(function (node) { present[node.id] = node; });
        data.links.forEach(function (link) {
            [link.source, link.target].forEach(function (id) {
                if (present[id]) return;
                var incident = data.links.filter(function (edge) { return edge.source === id || edge.target === id; });
                var authors = incident.map(function (edge) { return edge.author; });
                var author = authors.every(function (value) { return value === authors[0]; }) ? authors[0] : "both";
                var node = { id: id, label: id, type: "name", author: author, value: 1, turns: 0, occurrences: 0, attributes: {} };
                present[id] = node;
                nodes.push(node);
            });
        });
        return { nodes: nodes, links: data.links };
    }

    // HOST MESSAGES

    if (host) {
        host.addEventListener("message", function (event) {
            var message = event.data;
            if (!message || typeof message !== "object") return;

            if (message.kind === "snapshot") {
                snapshot = { nodes: message.nodes || [], links: message.links || [] };
                nodeOnlyMode = message.nodeOnlyMode === true;
                trailMode = message.trailMode === true;
                if (trailMode) snapshot = completeEndpoints(snapshot);
                authorLegend = message.authorLegend || [];
                kinds = readKinds(message.kinds);
                metals = readMetals(message.metals);
                portraits = readPortraits(message.portraits, snapshot.nodes);
                matchHighlight = message.matchHighlight || null;
                selectedNodeTypes = null;
                selectedEdgeTypes = null;
                selectedNodeIds = null;
                selectedMatchIds = null;
                selectedNodeId = null;
                places = Object.create(null);
                apply();
                post({ kind: "rendered", nodes: snapshot.nodes.length, lines: snapshot.links.length });

                // Only a fresh read refits, so a filter change does not yank the view out from under whatever the user was looking at.
                startSettleFit();
                return;
            }

            if (message.kind === "filter") {
                selectedNodeTypes = message.nodeTypes ? message.nodeTypes.map(lower) : null;
                selectedEdgeTypes = message.edgeTypes ? message.edgeTypes.map(lower) : null;

                // Array.isArray rather than truthiness, because [] is truthy in one place and falsy nowhere - and an empty array is a real answer here, not a missing one.
                if (Array.isArray(message.nodeIds)) {
                    selectedNodeIds = Object.create(null);
                    message.nodeIds.forEach(function (id) { selectedNodeIds[id] = true; });
                } else {
                    selectedNodeIds = null;
                }

                // Same shape, same reasoning, a different question: which of the drawn nodes the keyword actually named.
                if (Array.isArray(message.matchedIds)) {
                    selectedMatchIds = Object.create(null);
                    message.matchedIds.forEach(function (id) { selectedMatchIds[id] = true; });
                } else {
                    selectedMatchIds = null;
                }

                switchOff(message.switchedOff);

                hiddenAuthors = Object.create(null);
                if (Array.isArray(message.hiddenAuthors))
                    message.hiddenAuthors.forEach(function (author) { hiddenAuthors[lower(author)] = true; });

                authorStrength = Object.create(null);
                if (message.authorStrength && typeof message.authorStrength === "object")
                    Object.keys(message.authorStrength).forEach(function (author) { authorStrength[lower(author)] = message.authorStrength[author]; });

                // Size and colour are accessors force-graph memoises per node, so changing which nodes are matched is not visible until they are re-evaluated.
                apply();
                return;
            }

            // A kind or tier switched on or off changes what is drawn and nothing about where.
            if (message.kind === "switches" && switchOff(message.off)) apply(true);
        });

        post({ kind: "ready" });
    }

    function post(payload) {
        if (host) host.postMessage(payload);
    }

    // ------------------------------------------------------------------------------------------

    function lower(value) {
        return (value || "").toLowerCase();
    }

    function truncate(value, max) {
        value = String(value == null ? "" : value);
        return value.length <= max ? value : value.slice(0, max - 1) + "\u2026";
    }

    // COLOUR NOW ENCODES AUTHOR, WHERE IT USED TO ENCODE TYPE, AND THAT TRADE IS DELIBERATE.
    function colorForAuthor(bucket) {
        var key = lower(bucket);

        for (var i = 0; i < authorLegend.length; i++) {
            if (lower(authorLegend[i].bucket) === key) return authorLegend[i].color;
        }

        // Before the first snapshot arrives there is no legend and nothing is drawn.
        return "#5A6472";
    }

    // A word's own strength times its speaker's, so the side bar's Eve slider fades her words without touching the user's.
    function strengthFor(item) {
        return (typeof item.strength === "number" ? item.strength : 1) * speakerStrength(item);
    }

    function speakerStrength(item) {
        var speaker = authorStrength[lower(item.author)];
        return typeof speaker === "number" ? speaker : 1;
    }

    // 3d-force-graph multiplies its opacity by the colour's alpha, so the host's strength rides in the colour; a match stays solid.
    function withStrength(hex, strength) {
        if (typeof strength !== "number" || strength >= 1 || !/^#[0-9a-f]{6}$/i.test(hex)) return hex;
        var value = parseInt(hex.slice(1), 16);
        return "rgba(" + (value >> 16) + "," + ((value >> 8) & 255) + "," + (value & 255) + "," + strength + ")";
    }

    // "provide 12": the walk count beside the name, left off a thing walked once so the page is not covered in ones.
    function withCount(text, count) {
        return typeof count === "number" && count > 1 ? text + " " + count : text;
    }

    // A MATCH IS RED, A NODE WITH A METAL FACE IS ITS METAL, AND EVERYTHING ELSE KEEPS ITS AUTHOR COLOUR.
    function colorForNode(node) {
        if (isMatched(node) && matchHighlight) return matchHighlight.color;
        var metal = faceOf(node, kinds[node.kind]) ? metals[node.tier] : null;
        return metal ? withStrength(metal.color, metalStrength(node)) : withStrength(colorForAuthor(node.author), strengthFor(node));
    }

    // force-graph uses nodeVal for sphere volume; the host supplies Turns as the base value.
    function sizeForNode(node) {
        var value = nodeOnlyMode ? Math.min(node.value || 1, MOST_TIMES_SMALLEST * MOST_TIMES_SMALLEST * MOST_TIMES_SMALLEST) : 1;
        if (!isMatched(node) || !matchHighlight) return value;

        var multiple = typeof matchHighlight.radiusMultiple === "number" ? matchHighlight.radiusMultiple : 1;
        return value * multiple * multiple * multiple;
    }

    function isMatched(node) {
        return selectedMatchIds !== null && selectedMatchIds[node.id] === true;
    }

    // Compares ENDPOINT IDENTITY, not the id strings, because force-graph rewrites source and target from ids into node object references the first time it renders.
    function isSelfLoop(link) {
        return endpointId(link.source) === endpointId(link.target);
    }

    function endpointId(endpoint) {
        return endpoint && typeof endpoint === "object" ? endpoint.id : endpoint;
    }

    window.addEventListener("resize", function () {
        graph.width(window.innerWidth).height(window.innerHeight);
    });

    graph.width(window.innerWidth).height(window.innerHeight);
})();
