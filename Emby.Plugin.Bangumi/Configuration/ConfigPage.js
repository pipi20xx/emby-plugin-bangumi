define(['baseView', 'emby-scroller', 'emby-select', 'emby-input', 'emby-checkbox', 'emby-button'], function (BaseView) {
    'use strict';

    function View() {
        BaseView.apply(this, arguments);
        var pluginId = "41b59f1b-a6cf-474a-b416-785379cbd856";
        var container = document.querySelector('#bangumiConfigurationPage:not(.hide)');
        var configuration = {};
        var oauthStateLoaded = false;
        var archiveLastSize = 0;
        var archiveLastTime = 0;
        var archiveStartTime = 0;

        function escapeHtml(value) {
            return String(value === null || value === undefined ? '' : value).replace(/[&<>"']/g, function (c) {
                return { '&': '&amp;', '<': '&lt;', '>': '&gt;', '"': '&quot;', "'": '&#39;' }[c];
            });
        }

        function windowMessageHandler(e) {
            if (e.data === 'BANGUMI-OAUTH-COMPLETE') {
                wrapLoading(loadOAuthState());
            }
        }

        function loadOAuthState() {
            return ApiClient.getJSON(ApiClient.getUrl('/Bangumi/OAuthState')).then(function (data) {
                oauthStateLoaded = true;
                if (!data) {
                    container.querySelector('#bangumi-oauth-btn').textContent = '授权登录 Bangumi';
                    container.querySelector('#bangumi-oauth-btn').style.display = '';
                    container.querySelector('#bangumi-oauth-refresh').style.display = 'none';
                    container.querySelector('#bangumi-oauth-delete').style.display = 'none';
                    container.querySelector('.bangumi-user-info .user-avatar').innerHTML = '<span class="material-icons person"></span>';
                    container.querySelector('.bangumi-user-info .user-name').textContent = '未登录';
                    container.querySelector('.bangumi-oauth-status').innerHTML = '';
                    return;
                }
                container.querySelector('#bangumi-oauth-btn').textContent = '重新授权';
                container.querySelector('#bangumi-oauth-btn').style.display = 'none';
                container.querySelector('#bangumi-oauth-refresh').style.display = '';
                container.querySelector('#bangumi-oauth-delete').style.display = '';
                container.querySelector('.bangumi-user-info .user-avatar').innerHTML = data.avatar
                    ? '<img src="' + data.avatar + '" />'
                    : '<span class="material-icons person"></span>';
                container.querySelector('.bangumi-user-info .user-name').textContent = data.nickname || 'Bangumi 用户';
                container.querySelector('.bangumi-user-info .profile-link').href = data.url;
                container.querySelector('.bangumi-oauth-status').innerHTML = '<p><span class="material-icons schedule"></span> 授权时间: ' + new Date(data.effective).toLocaleString() + '</p><p><span class="material-icons more_time"></span> 过期时间: ' + new Date(data.expire).toLocaleString() + '</p>';
            });
        }

        function loadConfiguration() {
            return ApiClient.getPluginConfiguration(pluginId).then(function (config) {
                configuration = config;
                Object.keys(config).forEach(function (configKey) {
                    var element = container.querySelector('#' + configKey);
                    if (!element) return;
                    if (element.type === 'checkbox') {
                        element.checked = config[configKey];
                    } else if (element.tagName === 'SELECT') {
                        var val = config[configKey];
                        element.value = val;
                        // 兼容枚举被序列化成数字的情况（如 ArchiveUsageMode = 0/1/2）。
                        if (element.value !== String(val) && val !== null && val !== undefined && !isNaN(parseInt(val, 10))) {
                            var idx = parseInt(val, 10);
                            if (idx >= 0 && idx < element.options.length) element.selectedIndex = idx;
                        }
                    } else {
                        element.value = config[configKey];
                    }
                });
            });
        }

        function saveConfiguration() {
            var config = Object.assign({}, configuration);
            var elements = container.querySelectorAll('input,select');
            for (var i = 0; i < elements.length; i++) {
                var element = elements[i];
                if (element.hasAttribute('data-config-ignore')) continue;
                if (element.type === 'checkbox') {
                    config[element.id] = element.checked;
                } else {
                    config[element.id] = element.value;
                }
            }
            return wrapLoading(ApiClient.updatePluginConfiguration(pluginId, config)
                .then(Dashboard.processPluginConfigurationUpdateResult));
        }

        function loadUpdateInfo() {
            return ApiClient.getJSON(ApiClient.getUrl('/Bangumi/Update/Check?remote=false')).then(function (res) {
                var v = res && (res.CurrentVersion || res.currentVersion);
                if (v) {
                    container.querySelector('#bangumi-current-version').textContent = v;
                }
            }, function () { });
        }

        function setArchiveStatusText(text) {
            var el = container.querySelector('#bangumi-archive-status');
            if (el) el.textContent = text || '';
        }

        function setArchiveProgress(percent, visible) {
            var wrap = container.querySelector('#bangumi-archive-progress');
            var bar = container.querySelector('#bangumi-archive-bar');
            if (!wrap || !bar) return;
            if (visible) {
                wrap.style.display = '';
                var p = Math.max(0, Math.min(100, percent || 0));
                bar.style.width = p + '%';
            } else {
                wrap.style.display = 'none';
                bar.style.width = '0%';
            }
        }

        function loadArchiveStatus() {
            return ApiClient.getJSON(ApiClient.getUrl('/Bangumi/Archive/Status')).then(function (res) {
                var proxyEl = container.querySelector('#bangumi-archive-proxy');
                if (proxyEl) proxyEl.textContent = (res && (res.Proxy || res.proxy)) || '未配置（直连）';
                var cancelBtn = container.querySelector('#bangumi-archive-cancel');
                var running = res && (res.Running === true || res.running === true);
                if (cancelBtn) cancelBtn.style.display = running ? '' : 'none';

                var size = (res && (res.Size || res.size)) || 0;
                var progress = (res && (res.Progress || res.progress)) || 0;
                var ver = res && (res.Version || res.version);

                if (running) {
                    var now = Date.now();
                    if (archiveStartTime === 0) archiveStartTime = now;
                    var text = '正在更新离线库… ' + Math.round(progress) + '%';
                    if (archiveLastTime > 0 && size > archiveLastSize) {
                        var bps = (size - archiveLastSize) / ((now - archiveLastTime) / 1000);
                        if (bps > 0) {
                            text += ' · ' + (bps / 1048576).toFixed(2) + ' MB/s';
                            if (progress > 0.5 && progress < 100) {
                                var remainSec = Math.round((100 - progress) / progress * ((now - archiveStartTime) / 1000));
                                if (isFinite(remainSec) && remainSec > 0) text += ' · 剩余约 ' + remainSec + ' 秒';
                            }
                        }
                    }
                    archiveLastSize = size;
                    archiveLastTime = now;
                    setArchiveStatusText(text);
                    setArchiveProgress(progress, true);
                    setTimeout(loadArchiveStatus, 3000);
                    return;
                }

                archiveLastSize = 0;
                archiveLastTime = 0;
                archiveStartTime = 0;
                setArchiveProgress(0, false);

                if (!res || !(res.Exists === true || res.exists === true)) {
                    var msg = res && (res.Message || res.message);
                    if (msg) {
                        setArchiveStatusText('未就绪：' + msg);
                    } else {
                        setArchiveStatusText('未下载（' + ((res && (res.Path || res.path)) || '-') + '）');
                    }
                    return;
                }

                var mb = (size / 1048576).toFixed(1);
                var verText = ver ? (ver.Id || ver.id || '-') : '-';
                var counts = '';
                if (ver) {
                    var sc = ver.SubjectCount || ver.subjectCount || 0;
                    var ec = ver.EpisodeCount || ver.episodeCount || 0;
                    var pc = ver.PersonCount || ver.personCount || 0;
                    var cc = ver.CharacterCount || ver.characterCount || 0;
                    if (sc || ec || pc || cc) {
                        counts = ' · 条目 ' + sc + ' · 剧集 ' + ec + ' · 人物 ' + pc + ' · 角色 ' + cc;
                    }
                }
                var time = res.Time || res.time;
                setArchiveStatusText('已就绪 · 版本 ' + verText + ' · ' + mb + ' MB' + counts + (time ? ' · ' + new Date(time).toLocaleString() : ''));
            }, function () {
                setArchiveProgress(0, false);
                setArchiveStatusText('状态读取失败');
            });
        }

        function updateArchive() {
            if (!window.confirm('将从 GitHub 下载 Bangumi 离线数据库（约数百 MB），期间请勿重复操作。确定继续？')) return;
            archiveLastSize = 0;
            archiveLastTime = 0;
            archiveStartTime = Date.now();
            setArchiveStatusText('正在后台更新，请稍候…');
            setArchiveProgress(0, true);
            ApiClient.ajax({ type: 'POST', url: ApiClient.getUrl('/Bangumi/Archive/Update'), dataType: 'json' })
                .then(function () {
                    setTimeout(loadArchiveStatus, 1500);
                }, function (err) {
                    setArchiveProgress(0, false);
                    setArchiveStatusText('更新失败：' + (err && err.message ? err.message : '未知错误'));
                });
        }

        function deleteArchive() {
            if (!window.confirm('将删除本地离线数据库，确定继续？')) return;
            ApiClient.ajax({ type: 'POST', url: ApiClient.getUrl('/Bangumi/Archive/Delete'), dataType: 'json' })
                .then(function () {
                    loadArchiveStatus();
                }, function (err) {
                    setArchiveStatusText('删除失败：' + (err && err.message ? err.message : '未知错误'));
                });
        }

        function cancelArchive() {
            setArchiveStatusText('正在取消更新…');
            ApiClient.ajax({ type: 'POST', url: ApiClient.getUrl('/Bangumi/Archive/Cancel'), dataType: 'json' })
                .then(function () {
                    setTimeout(loadArchiveStatus, 1500);
                }, function (err) {
                    setArchiveStatusText('取消失败：' + (err && err.message ? err.message : '未知错误'));
                });
        }

        function loadLogs() {
            return ApiClient.getJSON(ApiClient.getUrl('/Bangumi/Logs')).then(function (res) {
                var statusEl = container.querySelector('#bangumi-log-status');
                var list = container.querySelector('#bangumi-log-list');
                if (!statusEl || !list) return;
                var enabled = res && (res.Enabled === true || res.enabled === true);
                var proxy = res && (res.Proxy || res.proxy);
                var entries = (res && (res.Entries || res.entries)) || [];
                statusEl.textContent = (enabled ? '已开启' : '已关闭') + ' · ' + entries.length + ' 条 · 代理：' + (proxy || '直连');
                if (!entries.length) {
                    list.innerHTML = '<div class="fieldDescription">' +
                        (enabled ? '暂无记录' : '日志未开启（勾选“开启操作日志”后开始记录）') + '</div>';
                    return;
                }
                var html = '';
                entries.slice(0, 200).forEach(function (e) {
                    var t = e.Time || e.time;
                    var cat = e.Category || e.category;
                    var msg = e.Message || e.message;
                    var ok = e.Success !== undefined ? e.Success : e.success;
                    var ms = e.ElapsedMs || e.elapsedMs || 0;
                    html += '<div class="bangumi-log-row' + (ok === false ? ' err' : '') + '">' +
                        '<span class="bangumi-log-time">' + escapeHtml(new Date(t).toLocaleTimeString()) + '</span>' +
                        '<span class="bangumi-log-cat">' + escapeHtml(cat) + '</span>' +
                        '<span class="bangumi-log-msg">' + escapeHtml(msg) + (ms ? ' <i>(' + ms + 'ms)</i>' : '') + '</span></div>';
                });
                list.innerHTML = html;
            }, function () {
                var statusEl = container.querySelector('#bangumi-log-status');
                if (statusEl) statusEl.textContent = '读取日志失败';
            });
        }

        function clearLogs() {
            ApiClient.ajax({ type: 'POST', url: ApiClient.getUrl('/Bangumi/Logs/Clear'), dataType: 'json' })
                .then(function () { loadLogs(); }, function () { loadLogs(); });
        }

        function setUpdateStatus(text) {
            container.querySelector('#bangumi-update-status').textContent = text || '';
        }

        function checkForUpdate() {
            var applyBtn = container.querySelector('#bangumi-apply-update');
            applyBtn.style.display = 'none';
            var restartBtn = container.querySelector('#bangumi-restart-server');
            if (restartBtn) restartBtn.style.display = 'none';
            setUpdateStatus('正在检测更新…');
            return ApiClient.getJSON(ApiClient.getUrl('/Bangumi/Update/Check?remote=true')).then(function (res) {
                var cur = res && (res.CurrentVersion || res.currentVersion);
                var latest = res && (res.LatestVersion || res.latestVersion);
                var error = res && (res.Error || res.error);
                var hasUpdate = res && (res.HasUpdate === true || res.hasUpdate === true);
                container.querySelector('#bangumi-current-version').textContent = cur || '-';
                if (!res || error) {
                    container.querySelector('#bangumi-latest-version').textContent = '-';
                    setUpdateStatus('检测失败：' + (error || '请求失败'));
                    return;
                }
                container.querySelector('#bangumi-latest-version').textContent = latest || '-';
                if (hasUpdate) {
                    setUpdateStatus('发现新版本 ' + latest + '，可点击「立即更新」。');
                    applyBtn.style.display = '';
                } else {
                    setUpdateStatus('已是最新版本。');
                }
            }, function (err) {
                setUpdateStatus('检测失败：' + (err && err.message ? err.message : '请检查网络或代理'));
            });
        }

        function applyUpdate() {
            if (!window.confirm('将下载并替换插件 DLL，完成后需要重启 Emby 才会生效。确定继续？')) return;
            var applyBtn = container.querySelector('#bangumi-apply-update');
            applyBtn.disabled = true;
            setUpdateStatus('正在下载更新…');
            ApiClient.ajax({
                type: 'POST',
                url: ApiClient.getUrl('/Bangumi/Update/Apply'),
                dataType: 'json'
            }).then(function (res) {
                applyBtn.disabled = false;
                var ok = res && (res.Success === true || res.success === true);
                var msg = res && (res.Message || res.message);
                var ver = res && (res.Version || res.version);
                if (ok) {
                    setUpdateStatus((msg || '更新完成') + (ver ? '（' + ver + '）' : '') + ' 可点击「重启 Emby」立即生效。');
                    applyBtn.style.display = 'none';
                    var restartBtn = container.querySelector('#bangumi-restart-server');
                    if (restartBtn) restartBtn.style.display = '';
                } else {
                    setUpdateStatus('更新失败：' + (msg || '未知错误'));
                }
            }, function (err) {
                applyBtn.disabled = false;
                setUpdateStatus('更新失败：' + (err && err.message ? err.message : '请检查网络或代理'));
            });
        }

        function restartServer() {
            var btn = container.querySelector('#bangumi-restart-server');
            if (btn) btn.disabled = true;
            setUpdateStatus('正在重启 Emby，请稍候…');
            var call;
            try {
                if (window.ApiClient && typeof ApiClient.restartServer === 'function') {
                    call = ApiClient.restartServer();
                } else {
                    call = ApiClient.ajax({ type: 'POST', url: ApiClient.getUrl('/System/Restart') });
                }
            } catch (e) {
                setUpdateStatus('重启失败：' + (e && e.message ? e.message : '未知错误'));
                if (btn) btn.disabled = false;
                return;
            }

            // Emby 重启时连接会短暂中断，稍后刷新页面（失败也刷新，尽量让页面恢复）
            var scheduleReload = function () {
                setTimeout(function () { window.location.reload(); }, 15000);
            };
            if (call && typeof call.then === 'function') {
                call.then(scheduleReload, scheduleReload);
            } else {
                scheduleReload();
            }
        }

        function setupTabs() {
            var tabs = container.querySelectorAll('.bangumi-tab');
            var panels = container.querySelectorAll('.bangumi-tab-panel');
            Array.prototype.forEach.call(tabs, function (tab) {
                tab.addEventListener('click', function () {
                    var name = tab.getAttribute('data-tab');
                    Array.prototype.forEach.call(tabs, function (t) {
                        t.classList.toggle('active', t === tab);
                    });
                    Array.prototype.forEach.call(panels, function (panel) {
                        panel.classList.toggle('hide', panel.getAttribute('data-tab') !== name);
                    });
                });
            });
        }

        function onLoad() {
            window.addEventListener("message", windowMessageHandler);
            if (!oauthStateLoaded) {
                wrapLoading(Promise.all([loadConfiguration(), loadOAuthState(), loadUpdateInfo(), loadArchiveStatus(), loadLogs()]));
            } else {
                // 已经加载过授权信息就不再重复请求，避免每次进入页面时“账号授权”重新闪烁/拉头像。
                Promise.all([loadConfiguration(), loadUpdateInfo(), loadArchiveStatus(), loadLogs()]);
            }
        }

        function onUnload() {
            window.removeEventListener("message", windowMessageHandler);
        }

        function wrapLoading(promise) {
            Dashboard.showLoadingMsg();
            promise.then(Dashboard.hideLoadingMsg, Dashboard.hideLoadingMsg);
        }

        container.addEventListener('viewshow', onLoad);
        container.addEventListener('viewhide', onUnload);

        setupTabs();

        container.querySelector('#bangumiConfigurationForm').addEventListener('change', saveConfiguration);

        container.querySelector('#bangumi-check-update').addEventListener('click', function (e) {
            e.preventDefault();
            checkForUpdate();
        });
        container.querySelector('#bangumi-apply-update').addEventListener('click', function (e) {
            e.preventDefault();
            applyUpdate();
        });
        container.querySelector('#bangumi-restart-server').addEventListener('click', function (e) {
            e.preventDefault();
            if (window.confirm('确定立即重启 Emby？重启期间服务会短暂中断，页面稍后会自动刷新。')) restartServer();
        });
        container.querySelector('#bangumi-archive-update').addEventListener('click', function (e) {
            e.preventDefault();
            updateArchive();
        });
        container.querySelector('#bangumi-archive-delete').addEventListener('click', function (e) {
            e.preventDefault();
            deleteArchive();
        });
        container.querySelector('#bangumi-archive-cancel').addEventListener('click', function (e) {
            e.preventDefault();
            cancelArchive();
        });
        container.querySelector('#bangumi-log-refresh').addEventListener('click', function (e) {
            e.preventDefault();
            loadLogs();
        });
        container.querySelector('#bangumi-log-clear').addEventListener('click', function (e) {
            e.preventDefault();
            if (window.confirm('清空当前操作日志？')) clearLogs();
        });
        container.querySelector('#EnableActionLog').addEventListener('change', function () {
            setTimeout(loadLogs, 800);
        });

        container.querySelector('#bangumi-oauth-btn').addEventListener('click', function (e) {
            e.preventDefault();
            window.open(ApiClient.getUrl('/Bangumi/Redirect?prefix=' + encodeURIComponent(ApiClient.serverAddress()) + '&user=' + ApiClient.getCurrentUserId()));
        });

        container.querySelector('#bangumi-oauth-manual-btn').addEventListener('click', function (e) {
            e.preventDefault();
            var tokenInput = container.querySelector('#BangumiAccessToken');
            var token = tokenInput.value.trim();
            if (!token) {
                Dashboard.alert({title: '错误', message: '请先粘贴 Access Token'});
                return;
            }
            wrapLoading(ApiClient.fetch({
                url: '/Bangumi/AccessToken?token=' + encodeURIComponent(token), type: 'POST'
            })
                .then(function () {
                    tokenInput.value = '';
                    Dashboard.alert('授权成功');
                    return loadOAuthState();
                })
                .catch(function (err) {
                    var message = '授权失败，请检查 Token 是否正确';
                    if (err && err.message) {
                        try {
                            var body = JSON.parse(err.message);
                            message = body.Message || body.message || err.message;
                        } catch (e) {
                            message = err.message;
                        }
                    }
                    Dashboard.alert({title: '错误', message: message});
                }));
        });

        container.querySelector('#bangumi-oauth-delete').addEventListener('click', function (e) {
            e.preventDefault();
            Dashboard.confirm('取消后将断开与 Bangumi 的连接，不再同步播放进度', '取消授权', function (confirmed) {
                if (!confirmed) return;
                ApiClient.fetch({url: '/Bangumi/OAuth', type: 'DELETE'})
                    .then(function () {
                        wrapLoading(loadOAuthState());
                    });
            });
        });

        container.querySelector('#bangumi-oauth-refresh').addEventListener('click', function (e) {
            e.preventDefault();
            wrapLoading(ApiClient.fetch({
                url: '/Bangumi/RefreshOAuthToken', type: 'POST'
            })
                .then(function () {
                    loadOAuthState();
                    Dashboard.alert('授权有效期已更新');
                }, function () {
                    Dashboard.alert({title: '错误', message: '续期失败，请尝试重新授权'});
                    container.querySelector('#bangumi-oauth-btn').style.display = '';
                    container.querySelector('#bangumi-oauth-refresh').style.display = 'none';
                }));
        });
    }

    Object.assign(View.prototype, BaseView.prototype);

    View.prototype.onResume = function (options) {
        BaseView.prototype.onResume.apply(this, arguments);
    };

    return View;
});
