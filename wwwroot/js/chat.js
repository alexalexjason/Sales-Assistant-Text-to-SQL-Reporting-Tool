// Chat page: sends each question to ?handler=Ask and renders the answer, the SQL used, and a "Flag for analyst" button.
(() => {
  'use strict';

  const form = document.getElementById('ask-form');
  const input = document.getElementById('question');
  const sendButton = document.getElementById('send');
  const thread = document.getElementById('thread');
  const tokenField = document.querySelector('input[name="__RequestVerificationToken"]');
  const token = tokenField ? tokenField.value : '';
  const numberPattern = /^-?[\d,]+(\.\d+)?%?$/;

  function el(tag, className, text) {
    const node = document.createElement(tag);
    if (className) node.className = className;
    if (text !== undefined && text !== null) node.textContent = String(text);
    return node;
  }

  function button(className, text) {
    const b = el('button', className, text);
    b.type = 'button';
    return b;
  }

  async function post(handler, body) {
    const response = await fetch(`?handler=${encodeURIComponent(handler)}`, {
      method: 'POST',
      headers: { 'Content-Type': 'application/json', 'RequestVerificationToken': token },
      body: JSON.stringify(body)
    });
    let data = null;
    try { data = await response.json(); } catch { /* not JSON */ }
    if (!response.ok) {
      throw new Error((data && data.error) || `The server returned an error (${response.status}).`);
    }
    return data;
  }

  function scrollToEnd() {
    thread.scrollTop = thread.scrollHeight;
  }

  function addQuestion(text) {
    const welcome = document.getElementById('welcome');
    if (welcome) welcome.remove();
    const row = el('div', 'msg user');
    row.append(el('div', 'bubble', text));
    thread.append(row);
    scrollToEnd();
  }

  function addPending() {
    const row = el('div', 'msg bot');
    const card = el('article', 'answer pending');
    const line = el('p', 'working');
    const timer = el('span', 'timer', '');
    line.append(el('span', 'spinner'), el('span', null, 'Working on it'), timer);
    card.append(line);
    row.append(card);
    thread.append(row);
    scrollToEnd();
    const started = Date.now();
    const handle = setInterval(() => {
      timer.textContent = `· ${Math.floor((Date.now() - started) / 1000)} s`;
    }, 1000);
    return { row, stop: () => clearInterval(handle) };
  }

  function buildTable(r) {
    const wrap = el('div', 'table-wrap');
    const table = el('table');
    const numeric = r.columns.map((_, i) => r.rows.every(row => row[i] === '' || numberPattern.test(row[i])));

    const head = el('thead');
    const headRow = el('tr');
    r.columns.forEach((name, i) => headRow.append(el('th', numeric[i] ? 'num' : null, name || `Column ${i + 1}`)));
    head.append(headRow);

    const body = el('tbody');
    r.rows.forEach(row => {
      const tr = el('tr');
      row.forEach((value, i) => tr.append(el('td', numeric[i] ? 'num' : null, value)));
      body.append(tr);
    });

    table.append(head, body);
    wrap.append(table);
    return wrap;
  }

  function buildReading(r) {
    const details = el('details', 'section');
    details.append(el('summary', null, 'How I read your question'));
    details.append(el('p', null, r.plan));
    if (r.assumptions && r.assumptions.length) {
      details.append(el('p', 'label', 'Assumptions'));
      const list = el('ul');
      r.assumptions.forEach(a => list.append(el('li', null, a)));
      details.append(list);
    }
    return details;
  }

  function buildSql(r, sql) {
    const details = el('details', 'section');
    details.append(el('summary', null, 'SQL used'));
    const pre = el('pre', 'sql');
    pre.append(el('code', null, sql));
    details.append(pre);

    if (r.critiqueVerdict === 'revised') {
      details.append(el('p', 'note', 'The self-check revised the first draft:'));
      const list = el('ul', 'note');
      (r.critiqueIssues || []).forEach(issue => list.append(el('li', null, issue)));
      details.append(list);
    }

    const copy = button('link-button', 'Copy SQL');
    copy.addEventListener('click', async () => {
      try {
        await navigator.clipboard.writeText(sql);
        copy.textContent = 'Copied';
      } catch {
        copy.textContent = 'Copy failed';
      }
      setTimeout(() => { copy.textContent = 'Copy SQL'; }, 1500);
    });
    details.append(copy);
    return details;
  }

  function buildFooter(r, card) {
    const footer = el('div', 'answer-foot');
    const calls = `${r.llmCalls} AI call${r.llmCalls === 1 ? '' : 's'}`;
    const meta = [r.businessRules ? 'Business rules on' : 'Business rules off', calls, `${(r.elapsedMs / 1000).toFixed(1)} s`];
    footer.append(el('span', 'meta', meta.join(' · ')));

    const flag = button('flag-button', 'Flag for analyst');
    flag.addEventListener('click', () => openFlagForm(r, card, flag));
    footer.append(flag);
    return footer;
  }

  function openFlagForm(r, card, flagButton) {
    flagButton.disabled = true;
    const box = el('div', 'flag-form');
    const note = el('textarea');
    note.rows = 2;
    note.maxLength = 2000;
    note.placeholder = 'What looks wrong? (optional)';
    const send = button('primary', 'Send to analyst');
    const cancel = button('link-button', 'Cancel');
    const actions = el('div', 'flag-actions');
    actions.append(send, cancel);
    box.append(note, actions);
    card.append(box);
    note.focus();

    cancel.addEventListener('click', () => {
      box.remove();
      flagButton.disabled = false;
    });

    send.addEventListener('click', async () => {
      send.disabled = true;
      send.textContent = 'Sending…';
      try {
        await post('Flag', { responseId: r.id, note: note.value });
        box.replaceWith(el('p', 'flagged', 'Flagged for analyst review. Thank you.'));
        flagButton.textContent = 'Flagged';
      } catch (err) {
        send.disabled = false;
        send.textContent = 'Send to analyst';
        const old = box.querySelector('.error-text');
        if (old) old.remove();
        box.append(el('p', 'note error-text', err.message));
      }
    });
  }

  function renderAnswer(r) {
    const card = el('article', `answer ${r.outcome}`);
    const singleValue = r.outcome === 'answered' && r.rowCount === 1 && r.columns.length === 1;

    if (r.outcome === 'declined') card.append(el('span', 'badge declined', 'Declined'));
    if (r.outcome === 'error') card.append(el('span', 'badge error', "Couldn't answer"));

    if (singleValue) {
      card.append(el('div', 'big-value', r.rows[0][0] === '' ? '(empty)' : r.rows[0][0]));
      card.append(el('div', 'big-label', r.columns[0] || 'Result'));
    } else {
      card.append(el('p', 'message', r.message));
    }

    if (r.executed && r.rowCount > 0 && !singleValue) card.append(buildTable(r));
    if (r.plan) card.append(buildReading(r));
    const sql = r.finalSql || r.generatedSql;
    if (sql) card.append(buildSql(r, sql));
    card.append(buildFooter(r, card));
    return card;
  }

  function renderFailure(message) {
    const card = el('article', 'answer error');
    card.append(el('span', 'badge error', "Couldn't answer"), el('p', 'message', message));
    return card;
  }

  function setBusy(busy) {
    sendButton.disabled = busy;
    input.disabled = busy;
  }

  function autosize() {
    input.style.height = 'auto';
    // scrollHeight leaves out the border, and the box is border-box, so add it back to avoid a stray scrollbar.
    const border = input.offsetHeight - input.clientHeight;
    input.style.height = `${Math.min(input.scrollHeight + border, 160)}px`;
  }

  async function ask(question) {
    addQuestion(question);
    input.value = '';
    autosize();
    setBusy(true);
    const pending = addPending();
    try {
      const r = await post('Ask', { question });
      pending.row.replaceChildren(renderAnswer(r));
    } catch (err) {
      pending.row.replaceChildren(renderFailure(err.message));
    } finally {
      pending.stop();
      setBusy(false);
      scrollToEnd();
      input.focus();
    }
  }

  input.addEventListener('input', autosize);
  input.addEventListener('keydown', e => {
    if (e.key === 'Enter' && !e.shiftKey) {
      e.preventDefault();
      form.requestSubmit();
    }
  });
  form.addEventListener('submit', e => {
    e.preventDefault();
    const question = input.value.trim();
    if (question && !sendButton.disabled) ask(question);
  });
  document.querySelectorAll('.chip').forEach(chip => {
    chip.addEventListener('click', () => {
      if (!sendButton.disabled) ask(chip.textContent.trim());
    });
  });
  input.focus();
})();
