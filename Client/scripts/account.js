// Customer account page: order history with cancellation requests, saved
// payment methods, and account info. Logged-out visitors go to login.html.
// Depends on customer-accounts.js, payment-cards.js, book-utils.js, reporting.js
// (order rows, dates, status labels), auth.js (navbar name), and Bootstrap.

// --- Cancellation policy (matches API/Services/OrderCancellationPolicy.cs) ---
// Returns are not offered. Within 7 days a customer asks to cancel some or all
// of an order's books, and an Admin accepts or denies the request.

const CANCELLATION_WINDOW_DAYS = 7;
const OTHER_CANCEL_REASON = 'Other';
const CANCEL_REASONS = [
    'Ordered by mistake', 'No longer needed', 'Found a better price',
    'Shipping takes too long', OTHER_CANCEL_REASON
];

// --- Page DOM references ---

const accountLoadMessage = document.getElementById('accountLoadMessage');
const accountContent = document.getElementById('accountContent');
const accountFirstName = document.getElementById('accountFirstName');
const accountLogoutButton = document.getElementById('accountLogoutButton');
const logoutError = document.getElementById('logoutError');

const orderMessage = document.getElementById('orderMessage');
const orderHistoryStatus = document.getElementById('orderHistoryStatus');
const orderHistoryEmpty = document.getElementById('orderHistoryEmpty');
const accountOrderList = document.getElementById('accountOrderList');

const cancelModalElement = document.getElementById('cancelModal');
const cancelModal = bootstrap.Modal.getOrCreateInstance(cancelModalElement);
const cancelForm = document.getElementById('cancelForm');
const cancelModalTitle = document.getElementById('cancelModalTitle');
const cancelSummary = document.getElementById('cancelSummary');
const cancelWholeOrderInput = document.getElementById('cancelWholeOrderInput');
const cancelItemList = document.getElementById('cancelItemList');
const cancelRefundPreview = document.getElementById('cancelRefundPreview');
const cancelReasonSelect = document.getElementById('cancelReasonSelect');
const cancelCommentsInput = document.getElementById('cancelCommentsInput');
const cancelCommentsHint = document.getElementById('cancelCommentsHint');
const cancelError = document.getElementById('cancelError');
const cancelSubmitButton = document.getElementById('cancelSubmitButton');

const paymentMessage = document.getElementById('paymentMessage');
const paymentStatus = document.getElementById('paymentStatus');
const paymentEmpty = document.getElementById('paymentEmpty');
const paymentList = document.getElementById('paymentList');
const addCardForm = document.getElementById('addCardForm');
const cardNameInput = document.getElementById('cardNameInput');
const cardNumberInput = document.getElementById('cardNumberInput');
const cardMonthSelect = document.getElementById('cardMonthSelect');
const cardYearSelect = document.getElementById('cardYearSelect');
const cardDefaultInput = document.getElementById('cardDefaultInput');
const addCardError = document.getElementById('addCardError');
const addCardButton = document.getElementById('addCardButton');

const profileForm = document.getElementById('profileForm');
const profileFirstName = document.getElementById('profileFirstName');
const profileLastName = document.getElementById('profileLastName');
const profileEmail = document.getElementById('profileEmail');
const profilePhone = document.getElementById('profilePhone');
const memberSince = document.getElementById('memberSince');
const profileMessage = document.getElementById('profileMessage');
const profileSaveButton = document.getElementById('profileSaveButton');

const passwordForm = document.getElementById('passwordForm');
const passwordFormEmail = document.getElementById('passwordFormEmail');
const currentPasswordInput = document.getElementById('currentPasswordInput');
const newPasswordInput = document.getElementById('newPasswordInput');
const confirmNewPasswordInput = document.getElementById('confirmNewPasswordInput');
const passwordMessage = document.getElementById('passwordMessage');
const passwordSaveButton = document.getElementById('passwordSaveButton');

// --- Page state ---

let accountCustomer = null;
let accountOrders = [];
let ordersLoading = false;
// The order the cancel form is open for: { order, trigger, done }.
let cancelTarget = null;
let cancelBusy = false;
let paymentMethods = [];
let paymentBusy = false;

// --- Shared helpers ---

// kind is 'success', 'danger', or 'warning'. An empty message hides the alert.
function showAlert(element, message, kind) {
    element.textContent = message;
    element.classList.remove('alert-success', 'alert-danger', 'alert-warning');
    element.classList.add('alert-' + (kind || 'danger'));
    element.classList.toggle('d-none', message === '');
}

const longDateFormatter = new Intl.DateTimeFormat('en-US', {
    month: 'long', day: 'numeric', year: 'numeric'
});

function formatLongDate(value) {
    const date = new Date(value);
    return Number.isNaN(date.getTime()) ? 'Date unavailable' : longDateFormatter.format(date);
}

// A 401 means the session ended (expired cookie or Reset Demo Data).
function redirectIfLoggedOut(error) {
    if (error.status !== 401) return false;
    window.location.replace('login.html');
    return true;
}

// Builds an element with text content only, so order data is never parsed as HTML.
function createElement(tag, className, text) {
    const element = document.createElement(tag);
    if (className) element.className = className;
    if (text !== undefined) element.textContent = text;
    return element;
}

function createButton(className, text, onClick) {
    const button = createElement('button', className, text);
    button.type = 'button';
    button.addEventListener('click', onClick);
    return button;
}

// Label/amount rows under the items; the last row is the bold total.
function createTotalsBlock(rows) {
    const block = createElement('div', 'order-totals pt-3');
    rows.forEach(function (row, index) {
        const line = createElement('div', index === rows.length - 1 ? 'fw-bold' : '');
        line.append(createElement('span', '', row[0]), createElement('span', '', row[1]));
        block.appendChild(line);
    });
    return block;
}

function getOrderItems(order) {
    return Array.isArray(order.items) ? order.items : [];
}

function formatTaxLabel(prefix, taxRate) {
    return prefix + ' (' + Math.round(taxRate * 100) + '%)';
}

// --- Order history ---

function getCancellationDeadline(order) {
    return new Date(new Date(order.date).getTime() + CANCELLATION_WINDOW_DAYS * 24 * 60 * 60 * 1000);
}

// One request per order, within the window.
function canRequestCancellation(order, now) {
    return !order.cancellation && now <= getCancellationDeadline(order);
}

function getStatusBadgeClass(order) {
    if (!order.cancellation) return 'text-bg-success';
    if (order.cancellation.status === 'Pending') return 'text-bg-warning';
    if (order.cancellation.status === 'Approved') return 'text-bg-secondary';
    return 'text-bg-danger';
}

function createCardHeader(titleText, badge, dateValue) {
    const header = createElement('div', 'card-header');
    const title = createElement('div', 'd-flex align-items-center gap-2');
    title.append(createElement('strong', '', titleText), badge);
    header.append(title, createElement('span', 'text-muted', formatOrderDate(dateValue)));
    return header;
}

function createAccountOrderCard(order, now) {
    const card = createElement('article', 'card mb-3 account-order');
    const status = getOrderStatusLabel(order);
    const badge = createElement('span', 'badge ' + getStatusBadgeClass(order), status);

    const body = createElement('div', 'card-body');
    getOrderItems(order).forEach(function (item) {
        body.appendChild(createOrderItemRow(item));
    });
    body.appendChild(createElement('p', 'member-price-note', 'Offer savings: ' + currencyFormatter.format(order.promotionSavings || 0) +
        ' · Rewards used: ' + currencyFormatter.format(order.rewardDiscount || 0) + ' · Points earned: ' + (order.pointsEarned || 0)));
    const totals = getOrderTotals(order);
    body.appendChild(createTotalsBlock([
        ['Subtotal', currencyFormatter.format(totals.subtotal)],
        [formatTaxLabel('Sales tax', totals.taxRate), currencyFormatter.format(totals.tax)],
        ['Total', currencyFormatter.format(totals.total)]
    ]));
    if (order.paymentMethod) {
        body.appendChild(createElement('p', 'text-muted small text-end mb-0 mt-2', 'Demo card: ' + order.paymentMethod));
    }
    const cancellation = order.cancellation;
    if (cancellation) {
        body.appendChild(createElement('p', 'small text-muted text-break mb-0 mt-2',
            'Cancellation reason: ' + cancellation.reason +
            (cancellation.comments ? ' (' + cancellation.comments + ')' : '')));
    }

    const footer = createElement('div', 'card-footer d-flex flex-wrap justify-content-between align-items-center gap-2');
    const deadline = formatLongDate(getCancellationDeadline(order));
    const whole = cancellation && isWholeOrderCancellation(order);
    const books = cancellation ? (whole ? 'the whole order' : formatCancelledItems(order)) : '';
    if (cancellation && cancellation.status === 'Pending') {
        footer.appendChild(createElement('span', 'text-muted',
            'You asked to cancel ' + books + ' on ' + formatLongDate(cancellation.requestedAt) +
            '. It is waiting for review. Refund if accepted: ' + currencyFormatter.format(cancellation.refundTotal) + '.'));
    } else if (cancellation && cancellation.status === 'Approved') {
        footer.appendChild(createElement('span', 'text-muted',
            (whole ? 'Cancelled' : 'Partially cancelled (' + books + ')') + ' on ' +
            formatLongDate(cancellation.decidedAt) + '. A demo refund of ' +
            currencyFormatter.format(cancellation.refundTotal) + ' was recorded for ' +
            (order.paymentMethod || 'the original demo payment') + '. No money moves.'));
    } else if (cancellation) {
        footer.appendChild(createElement('span', 'text-muted',
            'Your cancellation request was denied on ' + formatLongDate(cancellation.decidedAt) +
            '. The order stays as it is.'));
    } else if (canRequestCancellation(order, now)) {
        footer.appendChild(createElement('span', 'text-muted', 'You can ask to cancel by ' + deadline));
        const cancelButton = createButton('btn btn-sm btn-outline-danger', 'Cancel Order', function () {
            openCancelForm(order, cancelButton);
        });
        cancelButton.setAttribute('aria-label', 'Cancel order #' + order.id);
        footer.appendChild(cancelButton);
    } else {
        footer.appendChild(createElement('span', 'text-muted',
            'The ' + CANCELLATION_WINDOW_DAYS + '-day cancellation window closed on ' + deadline + '.'));
    }

    card.append(createCardHeader('Order #' + order.id, badge, order.date), body, footer);
    return card;
}

// Orders newest first. The cancellation tally is shown to Admins only.
function renderOrders() {
    const now = new Date();
    const orders = accountOrders.slice().sort(function (a, b) {
        return new Date(b.date) - new Date(a.date);
    });

    accountOrderList.innerHTML = '';
    orders.forEach(function (order) {
        accountOrderList.appendChild(createAccountOrderCard(order, now));
    });
    orderHistoryStatus.classList.add('d-none');
    orderHistoryEmpty.classList.toggle('d-none', accountOrders.length > 0);
}

async function refreshOrders() {
    if (ordersLoading) return;
    ordersLoading = true;
    accountOrderList.innerHTML = '';
    orderHistoryEmpty.classList.add('d-none');
    orderHistoryStatus.textContent = 'Loading orders...';
    orderHistoryStatus.classList.remove('d-none');

    try {
        accountOrders = await loadCustomerOrdersFromApi();
        renderOrders();
    } catch (error) {
        if (redirectIfLoggedOut(error)) return;
        orderHistoryStatus.textContent = 'Unable to load your orders. Refresh to retry. ' + error.message;
    } finally {
        ordersLoading = false;
    }
}

// --- Cancel form ---
// The customer picks the books (or the whole order) and says why; an Admin
// then accepts or denies the request.

// The refund preview, in whole cents. Matches CalculateRefund in
// API/Services/OrderCancellationPolicy.cs; the server's figure is final.
function calculateCancelRefund(order, selection) {
    const items = getOrderItems(order);
    const toCents = function (value) { return Math.round((value || 0) * 100); };
    const chosen = function (bookId) {
        const item = selection.find(function (item) { return item.bookId === bookId; });
        return item ? item.quantity : 0;
    };
    const subtotal = toCents(order.subtotal ?? order.total);
    const tax = toCents(order.tax);
    const total = toCents(order.total);
    const earned = order.pointsEarned || 0;
    const redeemed = order.pointsRedeemed || 0;

    if (items.every(function (line) { return chosen(line.bookId) === line.quantity; })) {
        return { subtotal: subtotal, tax: tax, total: total, pointsReversed: earned, pointsRestored: redeemed };
    }
    // The customer pays for what they keep: same unit prices, redeemed rewards
    // applied to the kept books first, tax recalculated (rounded half up).
    const keptMerchandise = items.reduce(function (sum, line) {
        return sum + toCents(line.price) * (line.quantity - chosen(line.bookId));
    }, 0);
    const discount = toCents(order.rewardDiscount);
    const keptDiscount = Math.min(discount, keptMerchandise);
    const keptSubtotal = keptMerchandise - keptDiscount;
    const keptTax = Math.floor((keptSubtotal * Math.round((order.taxRate || 0) * 10000) + 5000) / 10000);
    const keptEarned = earned === 0 ? 0 : Math.min(earned, Math.floor(keptSubtotal / 100));
    return {
        subtotal: subtotal - keptSubtotal,
        tax: tax - keptTax,
        total: total - keptSubtotal - keptTax,
        pointsReversed: earned - keptEarned,
        pointsRestored: Math.min(redeemed, Math.floor((discount - keptDiscount) / 500) * 100)
    };
}

// The checked books and copies: [{ bookId, quantity }].
function readCancelSelection() {
    return Array.from(cancelItemList.querySelectorAll('.cancel-item')).filter(function (row) {
        return row.querySelector('input[type="checkbox"]').checked;
    }).map(function (row) {
        return { bookId: Number(row.dataset.bookId), quantity: Number(row.querySelector('select').value) };
    });
}

function updateCancelPreview() {
    const order = cancelTarget.order;
    const selection = readCancelSelection();
    cancelItemList.querySelectorAll('.cancel-item').forEach(function (row) {
        row.querySelector('select').disabled = !row.querySelector('input[type="checkbox"]').checked;
    });
    cancelWholeOrderInput.checked = getOrderItems(order).every(function (line) {
        return selection.some(function (item) { return item.bookId === line.bookId && item.quantity === line.quantity; });
    });

    if (selection.length === 0) {
        cancelRefundPreview.textContent = 'Choose at least one book to cancel.';
        return;
    }
    const refund = calculateCancelRefund(order, selection);
    const points = [];
    if (refund.pointsReversed > 0) points.push(refund.pointsReversed + ' earned points removed');
    if (refund.pointsRestored > 0) points.push(refund.pointsRestored + ' redeemed points returned');
    cancelRefundPreview.textContent = 'Refund if accepted: ' + currencyFormatter.format(refund.total / 100) +
        (refund.tax > 0 ? ' (including ' + currencyFormatter.format(refund.tax / 100) + ' sales tax)' : '') + '.' +
        (points.length ? ' Points: ' + points.join(', ') + '.' : '');
}

// One row per book: a checkbox and how many copies (all of them to start).
function createCancelItemRow(line) {
    const id = 'cancelItem' + line.bookId;
    const row = createElement('div', 'cancel-item d-flex flex-wrap align-items-center gap-2');
    row.dataset.bookId = line.bookId;

    const checkbox = createElement('input', 'form-check-input mt-0');
    checkbox.type = 'checkbox';
    checkbox.id = id;
    checkbox.checked = true;
    const label = createElement('label', 'form-check-label flex-grow-1', line.title + ' ');
    label.htmlFor = id;
    label.appendChild(createElement('span', 'text-muted small', '(' + currencyFormatter.format(line.price) + ' each)'));

    const copies = createElement('select', 'form-select form-select-sm w-auto');
    copies.setAttribute('aria-label', 'Copies of ' + line.title + ' to cancel');
    for (let count = 1; count <= line.quantity; count++) copies.appendChild(new Option(String(count), String(count)));
    copies.value = String(line.quantity);
    copies.hidden = line.quantity === 1;

    checkbox.addEventListener('change', updateCancelPreview);
    copies.addEventListener('change', updateCancelPreview);
    row.append(checkbox, label, copies,
        createElement('span', 'text-muted small', line.quantity === 1 ? '1 copy' : 'of ' + line.quantity));
    return row;
}

// Checking it selects every copy of every book; unchecking clears the list.
cancelWholeOrderInput.addEventListener('change', function () {
    const whole = cancelWholeOrderInput.checked;
    cancelItemList.querySelectorAll('.cancel-item').forEach(function (row) {
        const copies = row.querySelector('select');
        row.querySelector('input[type="checkbox"]').checked = whole;
        copies.value = copies.options[copies.options.length - 1].value;
    });
    updateCancelPreview();
});

function openCancelForm(order, trigger) {
    cancelTarget = { order: order, trigger: trigger, done: false };

    cancelModalTitle.textContent = 'Cancel Order #' + order.id;
    cancelSummary.textContent = 'An administrator will review your request. Any refund is recorded for ' +
        (order.paymentMethod || 'your original payment method') + '. No money moves.';

    cancelItemList.innerHTML = '';
    getOrderItems(order).forEach(function (line) {
        cancelItemList.appendChild(createCancelItemRow(line));
    });
    cancelWholeOrderInput.checked = true;
    updateCancelPreview();

    cancelReasonSelect.innerHTML = '';
    cancelReasonSelect.appendChild(new Option('Choose a reason', ''));
    CANCEL_REASONS.forEach(function (reason) {
        cancelReasonSelect.appendChild(new Option(reason, reason));
    });
    cancelCommentsInput.value = '';
    updateCancelCommentsHint();
    showAlert(cancelError, '');
    cancelModal.show();
}

// Comments are required only for "Other".
function updateCancelCommentsHint() {
    const required = cancelReasonSelect.value === OTHER_CANCEL_REASON;
    cancelCommentsInput.required = required;
    cancelCommentsHint.textContent = required ? '(required)' : '(optional)';
}

cancelReasonSelect.addEventListener('change', updateCancelCommentsHint);

cancelModalElement.addEventListener('shown.bs.modal', function () {
    cancelReasonSelect.focus();
});

// After a request the order card is redrawn, so focus moves to the success
// message; otherwise it returns to the button that opened the form.
cancelModalElement.addEventListener('hide.bs.modal', function (event) {
    if (cancelBusy && !cancelTarget?.done) event.preventDefault();
});

cancelModalElement.addEventListener('hidden.bs.modal', function () {
    if (cancelTarget && cancelTarget.done) {
        orderMessage.focus();
    } else if (cancelTarget && cancelTarget.trigger.isConnected) {
        cancelTarget.trigger.focus();
    }
    cancelTarget = null;
});

cancelForm.addEventListener('submit', async function (event) {
    event.preventDefault();
    if (cancelBusy || !cancelTarget) return;

    const target = cancelTarget;
    const selection = readCancelSelection();
    const reason = cancelReasonSelect.value;
    const comments = cancelCommentsInput.value.trim();

    if (selection.length === 0) {
        showAlert(cancelError, 'Choose at least one book to cancel.');
        cancelWholeOrderInput.focus();
        return;
    }
    if (!reason) {
        showAlert(cancelError, 'Choose a reason from the list.');
        cancelReasonSelect.focus();
        return;
    }
    if (reason === OTHER_CANCEL_REASON && !comments) {
        showAlert(cancelError, 'Describe your reason when you choose Other.');
        cancelCommentsInput.focus();
        return;
    }

    cancelBusy = true;
    cancelSubmitButton.disabled = true;
    showAlert(cancelError, '');

    try {
        const updated = await requestOrderCancellationInApi(target.order.id, {
            items: selection,
            reason: reason,
            comments: comments || null
        });
        accountOrders = accountOrders.map(function (order) {
            return order.id === updated.id ? updated : order;
        });
        renderOrders();
        showAlert(orderMessage, 'Your request to cancel ' +
            (isWholeOrderCancellation(updated) ? 'order #' + updated.id : formatCancelledItems(updated) + ' from order #' + updated.id) +
            ' was sent. An administrator will accept or deny it.', 'success');
        target.done = true;
        cancelModal.hide();
    } catch (error) {
        if (redirectIfLoggedOut(error)) return;
        showAlert(cancelError, error.message);
        // Already requested, past the window, or gone: show the server's current history.
        if (error.status === 404 || error.status === 409) refreshOrders();
    } finally {
        cancelBusy = false;
        cancelSubmitButton.disabled = false;
    }
});

// --- Saved payment methods ---
// Card checks are shared with checkout in payment-cards.js.

// Returns { card } to send, or { error, field } to fix.
function readNewCardForm() {
    const result = readCardFields({
        name: cardNameInput, number: cardNumberInput, cvv: document.getElementById('cardCvvInput'), month: cardMonthSelect, year: cardYearSelect
    });
    if (result.card) result.card.makeDefault = cardDefaultInput.checked;
    return result;
}

function setPaymentBusy(busy) {
    paymentBusy = busy;
    addCardButton.disabled = busy;
    paymentList.querySelectorAll('button').forEach(function (button) {
        button.disabled = busy;
    });
}

function createPaymentCard(card, now) {
    const label = describePaymentMethod(card);
    const column = createElement('div', 'col-sm-6');
    const box = createElement('div', 'card h-100 payment-card');
    const body = createElement('div', 'card-body d-flex flex-column');

    const top = createElement('div', 'd-flex justify-content-between align-items-start gap-2 mb-2');
    const badges = createElement('div', 'd-flex gap-1');
    if (card.isDefault) badges.appendChild(createElement('span', 'badge text-bg-dark', 'Default'));
    if (isPaymentMethodExpired(card, now)) badges.appendChild(createElement('span', 'badge text-bg-warning', 'Expired'));
    top.append(createElement('strong', '', card.brand), badges);

    const actions = createElement('div', 'd-flex gap-2 mt-auto');
    if (!card.isDefault) {
        const defaultButton = createButton('btn btn-sm btn-outline-primary', 'Make Default', function () {
            changePaymentMethods(function () { return makeDefaultPaymentMethodInApi(card.id); },
                label + ' is now your default card.');
        });
        defaultButton.setAttribute('aria-label', 'Make ' + label + ' your default card');
        actions.appendChild(defaultButton);
    }
    const removeButton = createButton('btn btn-sm btn-outline-danger', 'Remove', function () {
        changePaymentMethods(function () { return removePaymentMethodInApi(card.id); },
            label + ' was removed.');
    });
    removeButton.setAttribute('aria-label', 'Remove ' + label);
    actions.appendChild(removeButton);

    body.append(
        top,
        createElement('div', 'payment-card-number mb-1', '•••• ' + card.last4),
        createElement('div', 'text-muted small mb-3', card.nameOnCard + ' · Expires ' + formatCardExpiry(card)),
        actions);
    box.appendChild(body);
    column.appendChild(box);
    return column;
}

function renderPaymentMethods() {
    const now = new Date();
    paymentList.innerHTML = '';
    paymentMethods.forEach(function (card) {
        paymentList.appendChild(createPaymentCard(card, now));
    });
    paymentStatus.classList.add('d-none');
    paymentEmpty.classList.toggle('d-none', paymentMethods.length > 0);
}

async function refreshPaymentMethods() {
    paymentStatus.textContent = 'Loading saved cards...';
    paymentStatus.classList.remove('d-none');

    try {
        paymentMethods = await loadPaymentMethodsFromApi();
        renderPaymentMethods();
    } catch (error) {
        if (redirectIfLoggedOut(error)) return;
        paymentStatus.textContent = 'Unable to load your saved cards. Refresh to retry. ' + error.message;
    }
}

// Runs one change to the saved cards; the API answers with the updated list.
async function changePaymentMethods(request, successMessage) {
    if (paymentBusy) return;
    setPaymentBusy(true);
    showAlert(paymentMessage, '');

    try {
        paymentMethods = await request();
        renderPaymentMethods();
        showAlert(paymentMessage, successMessage, 'success');
    } catch (error) {
        if (redirectIfLoggedOut(error)) return;
        showAlert(paymentMessage, error.message, 'danger');
        if (error.status === 404) refreshPaymentMethods();
    } finally {
        setPaymentBusy(false);
    }
}


addCardForm.addEventListener('submit', async function (event) {
    event.preventDefault();
    if (paymentBusy) return;
    showAlert(addCardError, '');

    const result = readNewCardForm();
    if (result.error) {
        showAlert(addCardError, result.error);
        result.field.focus();
        return;
    }

    setPaymentBusy(true);
    try {
        paymentMethods = await addPaymentMethodInApi(result.card);
        renderPaymentMethods();
        // Clear the form so the card number does not stay on screen.
        addCardForm.reset();
        showAlert(paymentMessage, describePaymentMethod(result.card) + ' was saved.', 'success');
    } catch (error) {
        if (redirectIfLoggedOut(error)) return;
        showAlert(addCardError, error.message);
    } finally {
        setPaymentBusy(false);
    }
});

// --- Account info and password ---

function showProfile(customer) {
    accountCustomer = customer;
    accountFirstName.textContent = customer.firstName;
    profileFirstName.value = customer.firstName;
    profileLastName.value = customer.lastName;
    profileEmail.value = customer.email;
    profilePhone.value = customer.phone || '';
    passwordFormEmail.value = customer.email;
    memberSince.textContent = formatLongDate(customer.createdAt);
}

profileForm.addEventListener('submit', async function (event) {
    event.preventDefault();
    profileSaveButton.disabled = true;
    showAlert(profileMessage, '');

    try {
        const customer = await updateCustomerProfileInApi({
            firstName: profileFirstName.value.trim(),
            lastName: profileLastName.value.trim(),
            email: profileEmail.value.trim(),
            phone: profilePhone.value.trim() || null
        });
        showProfile(customer);
        refreshAccountNavigation();
        showAlert(profileMessage, 'Your account info was saved.', 'success');
    } catch (error) {
        if (redirectIfLoggedOut(error)) return;
        showAlert(profileMessage, error.message, 'danger');
    } finally {
        profileSaveButton.disabled = false;
    }
});

passwordForm.addEventListener('submit', async function (event) {
    event.preventDefault();
    showAlert(passwordMessage, '');

    if (newPasswordInput.value !== confirmNewPasswordInput.value) {
        showAlert(passwordMessage, 'The new passwords do not match.', 'danger');
        confirmNewPasswordInput.focus();
        return;
    }

    passwordSaveButton.disabled = true;
    try {
        await changeCustomerPasswordInApi(currentPasswordInput.value, newPasswordInput.value);
        passwordForm.reset();
        passwordFormEmail.value = accountCustomer.email;
        showAlert(passwordMessage, 'Your password was changed.', 'success');
    } catch (error) {
        if (redirectIfLoggedOut(error)) return;
        showAlert(passwordMessage, error.message, 'danger');
    } finally {
        passwordSaveButton.disabled = false;
    }
});

accountLogoutButton.addEventListener('click', async function () {
    accountLogoutButton.disabled = true;
    showAlert(logoutError, '');

    try {
        await logOutCustomerInApi();
        window.location.replace('login.html');
    } catch (error) {
        showAlert(logoutError, 'Unable to log out. ' + error.message);
        accountLogoutButton.disabled = false;
    }
});

// --- Page initialization ---

async function initializeAccountPage() {
    let customer;
    try {
        customer = await loadCurrentCustomerFromApi();
    } catch (error) {
        showAlert(accountLoadMessage,
            'Unable to load your account. Check the connection and refresh. ' + error.message, 'warning');
        return;
    }

    if (!customer) {
        window.location.replace('login.html');
        return;
    }

    showAlert(accountLoadMessage, '');
    showProfile(customer);
    accountContent.classList.remove('d-none');
    refreshOrders();
    refreshPaymentMethods();
    refreshRewards();
}

fillCardExpirationChoices(cardMonthSelect, cardYearSelect);
initializeAccountPage();

// Back/forward can restore an old copy of the page; reload the account data.
window.addEventListener('pageshow', function (event) {
    if (event.persisted) initializeAccountPage();
});

async function refreshRewards() {
    try {
        const rewards = await sendCustomerRequest('GET', 'me/rewards');
        document.getElementById('rewardBalance').textContent = rewards.balance + ' points';
        document.getElementById('rewardRules').textContent = rewards.rules;
        const host = document.getElementById('rewardHistory'); host.replaceChildren();
        if (!rewards.history.length) host.textContent = 'Your first successful member purchase starts your points history.';
        rewards.history.forEach(entry => {
            const line = document.createElement('p');
            line.textContent = new Date(entry.date).toLocaleString() + ' · Order #' + entry.orderId + ' · ' + entry.kind + ': ' + (entry.points > 0 ? '+' : '') + entry.points + ' points';
            host.append(line);
        });
    } catch (error) { document.getElementById('rewardBalance').textContent = error.message; }
}
