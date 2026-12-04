// Shared Employee/Admin order history, search, status filter, and CSV export.
// On the Admin page, Admins also accept or deny cancellation requests here.

// --- Page state and DOM references ---

const orderHistoryList = document.getElementById('orderHistoryList');
const orderHistoryEmpty = document.getElementById('orderHistoryEmpty');
const orderSearchInput = document.getElementById('orderSearchInput');
const orderExportButton = document.getElementById('orderExportButton');
// All / Cancel Requests / Cancelled / Orders buttons; only the Admin page has them.
const orderStatusFilterInputs = document.querySelectorAll('input[name="orderStatusFilter"]');
// Admin page only: decision feedback and the waiting-requests count on the tab.
const orderHistoryMessage = document.getElementById('orderHistoryMessage');
const pendingCancellationBadge = document.getElementById('pendingCancellationBadge');
// admin.html marks the list; the API also allows decisions for Admins only.
const canReviewCancellations = orderHistoryList.dataset.reviewCancellations === 'true';
let cancellationDecisionBusy = false;

let displayedOrders = [];

// --- Loaded collection and refresh ---

let orderHistory = [];
let ordersLoading = false;

function getOrderStatusFilter() {
    const checked = document.querySelector('input[name="orderStatusFilter"]:checked');
    return checked ? checked.value : 'all';
}

// Applies the search box and the status filter, then redraws the list. Export
// uses the same displayed orders.
function showFilteredOrders() {
    const filter = getOrderStatusFilter();
    const searching = orderSearchInput.value.trim() !== '';
    displayedOrders = filterOrdersByStatus(getMatchingOrders(orderHistory, orderSearchInput.value), filter);

    renderOrderHistory(displayedOrders, orderHistory.length > 0, {
        orderHistoryList,
        orderHistoryEmpty,
        orderExportButton,
        emptyMessage: searching ? '' : getStatusFilterEmptyMessage(filter),
        allOrders: orderHistory,
        // The cancellation tally is for Admins only, not Employees.
        showCancellationTally: canReviewCancellations,
        onCancellationDecision: canReviewCancellations ? decideCancellation : undefined
    });
    updatePendingCancellationBadge();
}

// --- Cancellation requests (Admin page) ---

function showOrderHistoryMessage(message, success = false) {
    if (!orderHistoryMessage) return;
    orderHistoryMessage.textContent = message;
    orderHistoryMessage.classList.toggle('d-none', message === '');
    orderHistoryMessage.classList.toggle('alert-success', success);
    orderHistoryMessage.classList.toggle('alert-danger', !success);
}

function updatePendingCancellationBadge() {
    if (!pendingCancellationBadge) return;
    const pending = orderHistory.filter(isCancellationPending).length;
    pendingCancellationBadge.textContent = pending;
    pendingCancellationBadge.classList.toggle('d-none', pending === 0);
}

// decision is 'approve' or 'deny'. Accepting restocks the books, so the
// Admin catalog and reports reload afterward.
async function decideCancellation(order, decision, buttons) {
    if (cancellationDecisionBusy) return;
    cancellationDecisionBusy = true;
    buttons.forEach(function (button) { button.disabled = true; });
    showOrderHistoryMessage('');

    try {
        const updated = await decideCancellationInApi(order.id, decision);
        orderHistory = orderHistory.map(function (saved) {
            return saved.id === updated.id ? updated : saved;
        });
        showFilteredOrders();
        showOrderHistoryMessage(decision === 'approve'
            ? 'Order #' + updated.id + ': cancellation accepted (' + formatCancelledItems(updated) + '). ' +
                currencyFormatter.format(updated.cancellation.refundTotal) + ' refunded; those books are back in stock and the customer\'s points were adjusted.'
            : 'The cancellation request for order #' + updated.id + ' was denied. The order stays as it is.', true);
        if (typeof loadAdminCatalog === 'function') loadAdminCatalog();
    } catch (error) {
        showOrderHistoryMessage('Unable to update order #' + order.id + '. ' + error.message);
        buttons.forEach(function (button) { button.disabled = false; });
        // Already decided elsewhere or gone: show the server's current history.
        if (error.status === 404 || error.status === 409) refreshOrderHistory();
    } finally {
        cancellationDecisionBusy = false;
    }
}

// Clear prior results while loading; a failed request must not leave stale
// orders exportable as if they were the latest server history.
async function refreshOrderHistory() {
    if (ordersLoading) return;
    ordersLoading = true;
    displayedOrders = [];
    orderHistory = [];
    orderHistoryList.innerHTML = '';
    orderExportButton.disabled = true;
    orderHistoryEmpty.textContent = 'Loading orders...';
    orderHistoryEmpty.classList.remove('d-none');
    try {
        orderHistory = (await loadOrdersFromApi()).slice().sort(function (a, b) {
            return new Date(b.date).getTime() - new Date(a.date).getTime();
        });
        showFilteredOrders();
    } catch (error) {
        orderHistoryEmpty.textContent = 'Unable to load order history. Refresh to retry. ' + error.message;
    } finally {
        ordersLoading = false;
    }
}

// --- Page events and initialization ---

orderSearchInput.addEventListener('input', function () {
    if (ordersLoading || orderHistory.length === 0) return;
    showFilteredOrders();
});

orderStatusFilterInputs.forEach(function (input) {
    input.addEventListener('change', function () {
        if (ordersLoading || orderHistory.length === 0) return;
        showFilteredOrders();
    });
});

orderExportButton.addEventListener('click', function () {
    if (displayedOrders.length === 0) {
        return;
    }

    downloadOrderCsv(displayedOrders);
});

refreshOrderHistory();
window.addEventListener('pageshow', function (event) {
    if (event.persisted) refreshOrderHistory();
});
