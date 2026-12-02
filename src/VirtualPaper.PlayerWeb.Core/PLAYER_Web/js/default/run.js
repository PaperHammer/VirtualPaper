const scale = 1.05; // 缩放系数
let centerX;
let centerY;
let parallaxBackground;
let parallaxEnabled = false;
let volume = 0.8;
let speed = 1.0;
let muted = false;
let contentPaused = false;
let pendingContent = null;
let retiringContent = null;
let contentDisposed = false;
const contentLoadTimeout = 30000;
const contentTransitionTimeout = 600; // CSS 过渡 500ms，事件缺失时仍能完成清理

function resourceLoad(wallpaperType, filePath, requestId = null) {
    const tag = { RImage: 'img', RVideo: 'video', RWeb: 'iframe' }[wallpaperType];
    if (contentDisposed || !tag) return;
    cancelPendingContent();
    finishContentTransition();
    const current = document.getElementById('content');
    if (current) { current.classList.remove('fade-in'); current.style.opacity = '1'; }

    const container = document.createElement('div');
    container.className = 'content content-pending';
    container.draggable = false;
    const media = document.createElement(tag);
    media.className = tag === 'iframe' ? 'source rweb-frame' : 'source';
    media.draggable = false;
    if (tag === 'img') media.alt = '';
    if (tag === 'video') { media.loop = true; media.preload = 'auto'; media.muted = true; }
    if (tag === 'iframe') { media.setAttribute('frameborder', '0'); media.setAttribute('scrolling', 'no'); }
    container.appendChild(media);
    const load = { container, media, type: wallpaperType, requestId, timer: null, ready: null, failed: null, event: tag === 'video' ? 'loadeddata' : 'load' };
    pendingContent = load;
    load.failed = () => {
        if (pendingContent !== load) return;
        cancelPendingContent();
        console.error(`Wallpaper content could not be loaded: ${filePath}`);
    };
    load.ready = () => {
        if (pendingContent !== load) return;
        if (tag === 'img' && typeof media.decode === 'function')
            media.decode().then(() => commitContent(load), load.failed);
        else commitContent(load);
    };
    media.addEventListener(load.event, load.ready);
    media.addEventListener('error', load.failed);
    load.timer = setTimeout(load.failed, contentLoadTimeout);
    media.src = filePath;
    document.querySelector('.root').appendChild(container);
    // 缓存命中时事件可能已发生，仍需等待图片解码或视频首帧就绪
    if ((tag === 'img' && media.complete && media.naturalWidth > 0) || (tag === 'video' && media.readyState >= 2)) load.ready();
    return "resourceLoad success";
}

function clearContentLoad(load) {
    clearTimeout(load.timer);
    load.media.removeEventListener(load.event, load.ready);
    load.media.removeEventListener('error', load.failed);
}

function releaseContent(container) {
    const media = container.querySelector('.source');
    if (media?.tagName === 'VIDEO') { media.pause(); media.removeAttribute('src'); media.load(); }
    else if (media?.tagName === 'IFRAME') media.src = 'about:blank';
    else media?.removeAttribute('src');
    container.remove();
}

function cancelPendingContent() {
    if (!pendingContent) return;
    const load = pendingContent;
    pendingContent = null;
    clearContentLoad(load);
    releaseContent(load.container);
    notifyContentUpdate(load, false);
}

function cancelResourceLoad(requestId) {
    if (pendingContent?.requestId === requestId) cancelPendingContent();
}

function notifyContentUpdate(load, success) {
    window.chrome?.webview?.postMessage({ type: 'wallpaperUpdate', requestId: load.requestId, success });
}

function finishContentTransition() {
    if (!retiringContent) return;
    const retiring = retiringContent;
    retiringContent = null;
    clearTimeout(retiring.timer);
    retiring.container.removeEventListener('animationend', retiring.ended);
    releaseContent(retiring.container);
}

function commitContent(load) {
    // 快速切换或关闭后的迟到加载，不得替换最新内容
    if (contentDisposed || pendingContent !== load) return;
    pendingContent = null;
    clearContentLoad(load);
    const oldContent = document.getElementById('content');
    const oldVideo = document.getElementById('videoEle');
    if (oldVideo) { oldVideo.removeAttribute('id'); oldVideo.muted = true; }
    if (oldContent) {
        oldContent.removeAttribute('id');
        oldContent.className = 'content fade-out';
        oldContent.style.pointerEvents = 'none';
        const retiring = { container: oldContent, timer: null, ended: null };
        retiring.ended = event => { if (event.target === oldContent && event.animationName === 'fadeOut') finishContentTransition(); };
        retiringContent = retiring;
        oldContent.addEventListener('animationend', retiring.ended);
        retiring.timer = setTimeout(() => { if (retiringContent === retiring) finishContentTransition(); }, contentTransitionTimeout);
    }
    load.container.id = 'content';
    load.container.className = 'content fade-in';
    curVideoElementId = load.type === 'RVideo' ? 'videoEle' : null;
    if (curVideoElementId) load.media.id = curVideoElementId;
    parallaxBackground = load.container;
    applyFilter();
    if (!contentPaused) playCurrentVideo();
    notifyContentUpdate(load, true);
}

function playCurrentVideo() {
    const video = document.getElementById('videoEle');
    if (!video) return;
    try { video.play()?.catch(error => console.warn('Video playback could not start:', error)); }
    catch (error) { console.warn('Video playback could not start:', error); }
}

function videoRelease() {
    curVideoElementId = null;
    var videoElement = document.getElementById('videoEle');
    if (videoElement) {
        videoElement.pause();
        videoElement.removeAttribute('src');
        videoElement = null;

        return "videoRelease success";
    }
}

//在某些浏览器（例如 Chrome 70.0）中，如果没有设置 muted 属性，autoplay 将不会生效。
function play() {
    contentPaused = false;
    window.vpAtmosphere?.setPaused(false);
    playCurrentVideo();
    return "play success";
}

function playbackChanged(isPaused) {
    contentPaused = isPaused;
    window.vpAtmosphere?.setPaused(isPaused);
    var videoElement = document.getElementById('videoEle');
    if (videoElement) {
        if (isPaused) videoElement.pause();
        else playCurrentVideo();

        return "playbackChanged success";
    }
}

function audioMuteChanged(isMuted) {
    muted = isMuted;
    var videoElement = document.getElementById('videoEle');
    if (videoElement) {
        videoElement.muted = isMuted;

        return "audioMuteChanged success";
    }
}

window.addEventListener('pagehide', () => {
    contentDisposed = true;
    cancelPendingContent();
    finishContentTransition();
    const content = document.getElementById('content');
    if (content) releaseContent(content);
    curVideoElementId = null;
    parallaxBackground = null;
});

// function mouseMove(x, y) {
//     // 计算鼠标与中心点的相对位置百分比
//     const relX = (x - centerX) / centerX;
//     const relY = (y - centerY) / centerY;

//     const rotateX = relY * 2; // X轴旋转角度，根据Y轴偏移量调整
//     const rotateY = relX * 2; // Y轴旋转角度，根据X轴偏移量调整

//     parallaxBackground.style.transform = `scale(${scale}) rotateX(${rotateX}deg) rotateY(${rotateY}deg)`;
// }

// function mouseOut() {
//     parallaxBackground.style.transform = 'scale(1) rotateX(0deg) rotateY(0deg)';
// }

function updateDimensions(width, height) {
    centerX = width / 2;
    centerY = height / 2;
}

function startParallax() {
    parallaxEnabled = true;
}

function stopParallax() {
    parallaxEnabled = false;
    if (parallaxBackground) {
        parallaxBackground.style.transform = 'scale(1) rotateX(0deg) rotateY(0deg)';
    }
}

document.addEventListener('mousemove', (e) => {
    if (!parallaxEnabled || !parallaxBackground) return;
    const relX = (e.clientX - centerX) / centerX;
    const relY = (e.clientY - centerY) / centerY;
    parallaxBackground.style.transform =
        `scale(${scale}) rotateX(${relY * 2}deg) rotateY(${relX * 2}deg)`;
});

document.addEventListener('mouseleave', () => {
    if (!parallaxEnabled || !parallaxBackground) return;
    parallaxBackground.style.transform = 'scale(1) rotateX(0deg) rotateY(0deg)';
});
