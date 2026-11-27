// The hover box for the SVG charts. Each chart column (.hit) carries its title and rows in data-tip
// (see ChartMath.Tip); one shared box is filled in and placed beside the hovered column.
(function () {
    var box = null;

    function hide() { if (box) box.hidden = true; }

    function show(hit) {
        var tip;
        try { tip = JSON.parse(hit.getAttribute('data-tip')); } catch (e) { hide(); return; }
        if (!box) {
            box = document.createElement('div');
            box.className = 'viz-tip';
            box.setAttribute('role', 'tooltip');
            document.body.appendChild(box);
        }
        var head = document.createElement('div');
        head.className = 'tip-h';
        head.textContent = tip.t;
        var lines = [head];
        tip.r.forEach(function (r) {
            var row = document.createElement('div');
            row.className = 'tip-r';
            var label = document.createElement('span');
            label.textContent = r[0];
            row.appendChild(label);
            if (r[1]) {
                var value = document.createElement('span');
                value.className = 'tip-v';
                value.textContent = r[1];
                row.appendChild(value);
            }
            lines.push(row);
        });
        box.replaceChildren.apply(box, lines);
        box.hidden = false;

        // Right of the column, or left of it when there's no room; level with the top of the chart.
        var col = hit.getBoundingClientRect(), chart = (hit.ownerSVGElement || hit).getBoundingClientRect();
        var left = col.right + 8;
        if (left + box.offsetWidth > document.documentElement.clientWidth - 8) left = Math.max(8, col.left - 8 - box.offsetWidth);
        box.style.left = (left + window.scrollX) + 'px';
        box.style.top = (chart.top + 8 + window.scrollY) + 'px';
    }

    document.addEventListener('pointerover', function (e) {
        var hit = e.target.closest ? e.target.closest('.viz .hit[data-tip]') : null;
        if (hit) show(hit); else hide();
    });
    document.addEventListener('pointerout', function (e) { if (!e.relatedTarget) hide(); });
    window.addEventListener('scroll', hide, { passive: true });
})();
