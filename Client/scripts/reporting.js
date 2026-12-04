// Shared sales calculations and report rendering.
// Depends on book-utils.js and api.js. Page state and DOM targets are passed in.

// --- Order reporting ---

// Aggregate sold quantities by identity, retaining historical snapshot titles.
function getBestSellingItems(orders, limit) {
    const salesByBook = {};

    // Cancelled copies are not sales.
    orders.forEach(function (order) {
        const orderItems = Array.isArray(order.items)
            ? order.items
            : [];

        orderItems.forEach(function (item) {
            // Guard reporting against an incomplete item response.
            const ordered = Number.isInteger(item.quantity) && item.quantity > 0
                ? item.quantity
                : 1;
            const quantity = ordered - getCancelledQuantity(order, item.bookId);
            if (quantity <= 0) return;

            const hasBookId = Number.isInteger(item.bookId);
            const key = hasBookId
                ? 'book-' + item.bookId
                : 'title-' + item.title;

            if (!salesByBook[key]) {
                salesByBook[key] = {
                    bookId: hasBookId ? item.bookId : null,
                    title: item.title || 'Unknown title',
                    quantity: 0
                };
            }

            salesByBook[key].quantity += quantity;
        });
    });

    const rankedItems = Object.values(salesByBook).sort(function (a, b) {
        if (b.quantity !== a.quantity) {
            return b.quantity - a.quantity;
        }

        return a.title.localeCompare(b.title);
    });

    if (Number.isInteger(limit) && limit >= 0) {
        return rankedItems.slice(0, limit);
    }

    return rankedItems;
}

// --- Order display and search ---

function formatOrderDate(dateValue) {
    const date = new Date(dateValue);

    if (Number.isNaN(date.getTime())) {
        return 'Date unavailable';
    }

    return date.toLocaleString();
}

// --- Cancellations ---
// A customer can ask to cancel some or all of an order's books from their
// account within 7 days (order.cancellation, with its books in items and the
// refund worked out by the server). An Admin accepts or denies the request;
// only an accepted cancellation takes those books out of sales. Returns are
// not offered.

// True once an Admin accepted the cancellation (some or all of the books).
function isCancellationApproved(order) {
    return Boolean(order.cancellation) && order.cancellation.status === 'Approved';
}

function isCancellationPending(order) {
    return Boolean(order.cancellation) && order.cancellation.status === 'Pending';
}

// True when the cancellation covers every copy of every book in the order.
function isWholeOrderCancellation(order) {
    const cancelled = order.cancellation ? order.cancellation.items || [] : [];
    return (order.items || []).every(function (line) {
        return cancelled.some(function (item) {
            return item.bookId === line.bookId && item.quantity === line.quantity;
        });
    });
}

// Copies of a book that an accepted cancellation took out of the sale.
function getCancelledQuantity(order, bookId) {
    if (!isCancellationApproved(order)) return 0;
    return (order.cancellation.items || []).reduce(function (sum, item) {
        return sum + (item.bookId === bookId ? item.quantity : 0);
    }, 0);
}

// "1 × Title, 2 × Title" for the books in the cancellation.
function formatCancelledItems(order) {
    return (order.cancellation.items || []).map(function (item) {
        const line = (order.items || []).find(function (line) { return line.bookId === item.bookId; });
        return item.quantity + ' × ' + (line ? line.title : 'Book #' + item.bookId);
    }).join(', ');
}

function getOrderStatusLabel(order) {
    if (!order.cancellation) return 'Completed';
    if (order.cancellation.status === 'Pending') return 'Cancellation Requested';
    if (order.cancellation.status === 'Approved') {
        return isWholeOrderCancellation(order) ? 'Cancelled' : 'Partially Cancelled';
    }
    return 'Cancellation Denied';
}

// The customer's tally (Admin portal only): how many of their orders had a
// cancellation accepted, whether for some or all of the books.
function getCancellationTally(orders, customerId) {
    if (!customerId) return 0;
    return orders.filter(function (order) {
        return order.customerId === customerId && isCancellationApproved(order);
    }).length;
}

// One line for staff: the books, when it was asked or decided, by whom, why,
// and the refund.
function describeCancellation(order) {
    const cancellation = order.cancellation;
    const books = (isWholeOrderCancellation(order) ? 'Whole order: ' : 'Books: ') + formatCancelledItems(order);
    const reason = 'Reason: ' + cancellation.reason +
        (cancellation.comments ? ' (' + cancellation.comments + ')' : '');
    const decidedBy = cancellation.decidedBy ? ' by ' + cancellation.decidedBy : '';
    const refund = currencyFormatter.format(cancellation.refundTotal);

    if (cancellation.status === 'Pending') {
        return 'Cancellation requested on ' + formatOrderDate(cancellation.requestedAt) + ' · ' + books +
            ' · Refund if accepted: ' + refund + ' · ' + reason;
    }
    if (cancellation.status === 'Approved') {
        return getOrderStatusLabel(order) + ' on ' + formatOrderDate(cancellation.decidedAt) + decidedBy +
            ' · ' + books + ' · Refunded ' + refund + ' · ' + reason;
    }
    return 'Cancellation denied on ' + formatOrderDate(cancellation.decidedAt) + decidedBy +
        ' · Requested ' + formatOrderDate(cancellation.requestedAt) + ' · ' + books + ' · ' + reason;
}

function createOrderItemRow(item) {
    const quantity = Number.isInteger(item.quantity) ? item.quantity : 1;
    const unitPrice = typeof item.price === 'number' ? item.price : 0;
    const lineTotal = quantity * unitPrice;

    const row = document.createElement('div');
    row.className = 'd-flex justify-content-between align-items-start border-bottom py-2';

    const itemDetails = document.createElement('div');

    const title = document.createElement('div');
    title.className = 'fw-semibold';
    title.textContent = item.title || 'Unknown title';

    const quantityAndPrice = document.createElement('div');
    quantityAndPrice.className = 'text-muted small';
    quantityAndPrice.textContent = quantity + ' x ' + currencyFormatter.format(unitPrice);

    itemDetails.append(title, quantityAndPrice);

    const total = document.createElement('span');
    total.textContent = currencyFormatter.format(lineTotal);

    row.append(itemDetails, total);
    return row;
}

// options.cancellationTally: the customer's cancelled-order count, shown on
// account orders in the Admin portal only. options.onCancellationDecision(order, 'approve' | 'deny',
// buttons): shows Accept / Deny on a pending request (Admin portal only).
function createOrderCard(order, options = {}) {
    const card = document.createElement('article');
    card.className = 'card mb-3';

    const cardHeader = document.createElement('div');
    cardHeader.className = 'card-header d-flex justify-content-between flex-wrap gap-2';

    const orderId = document.createElement('strong');
    orderId.textContent = 'Order #' + (order.id || 'Unknown');

    const orderTitle = document.createElement('span');
    orderTitle.append(orderId);

    if (order.cancellation) {
        const status = document.createElement('span');
        status.className = 'badge ms-2 ' + (isCancellationPending(order) ? 'text-bg-warning' : 'text-bg-secondary');
        status.textContent = getOrderStatusLabel(order);
        orderTitle.append(status);
    }

    const orderDate = document.createElement('span');
    orderDate.className = 'text-muted';
    orderDate.textContent = formatOrderDate(order.date);

    cardHeader.append(orderTitle, orderDate);

    const cardBody = document.createElement('div');
    cardBody.className = 'card-body';

    const customer = document.createElement('p');
    customer.className = 'mb-3';

    const customerName = order.customerName || 'Guest customer';
    const customerEmail = order.customerEmail || 'Email not recorded';

    customer.textContent = customerName + ' - ' + customerEmail +
        (order.paymentMethod ? ' - Demo card: ' + order.paymentMethod : '');
    cardBody.appendChild(customer);

    const items = Array.isArray(order.items) ? order.items : [];

    items.forEach(function (item) {
        cardBody.appendChild(createOrderItemRow(item));
    });

    if (items.length === 0) {
        const missingItems = document.createElement('p');
        missingItems.className = 'text-muted';
        missingItems.textContent = 'No item details are available for this order.';
        cardBody.appendChild(missingItems);
    }

    const orderTotal = document.createElement('div');
    orderTotal.className = 'text-end fw-bold pt-3';
    orderTotal.textContent = formatPurchaseTotals(getOrderTotals(order));

    cardBody.appendChild(orderTotal);
    const savings = document.createElement('p'); savings.className = 'text-end member-price-note';
    savings.textContent = 'Offer savings: ' + currencyFormatter.format(order.promotionSavings || 0) + ' · Rewards used: ' + currencyFormatter.format(order.rewardDiscount || 0) +
        ' · Points redeemed / earned: ' + (order.pointsRedeemed || 0) + ' / ' + (order.pointsEarned || 0);
    cardBody.appendChild(savings);

    if (order.customerId && typeof options.cancellationTally === 'number') {
        const tally = document.createElement('p');
        tally.className = 'text-end small text-muted mb-0';
        tally.textContent = 'Cancelled orders for this customer: ' + options.cancellationTally;
        cardBody.appendChild(tally);
    }

    if (order.cancellation) {
        const note = document.createElement('div');
        note.className = 'cancellation-note mt-3';
        note.textContent = describeCancellation(order);
        cardBody.appendChild(note);
    }

    if (isCancellationPending(order) && options.onCancellationDecision) {
        const actions = document.createElement('div');
        actions.className = 'd-flex justify-content-end gap-2 mt-2';

        const acceptButton = document.createElement('button');
        acceptButton.type = 'button';
        acceptButton.className = 'btn btn-sm btn-success';
        acceptButton.textContent = 'Accept Cancellation';
        acceptButton.setAttribute('aria-label', 'Accept cancellation of order #' + order.id);

        const denyButton = document.createElement('button');
        denyButton.type = 'button';
        denyButton.className = 'btn btn-sm btn-outline-danger';
        denyButton.textContent = 'Deny';
        denyButton.setAttribute('aria-label', 'Deny cancellation of order #' + order.id);

        const buttons = [acceptButton, denyButton];
        acceptButton.addEventListener('click', function () {
            options.onCancellationDecision(order, 'approve', buttons);
        });
        denyButton.addEventListener('click', function () {
            options.onCancellationDecision(order, 'deny', buttons);
        });

        actions.append(acceptButton, denyButton);
        cardBody.appendChild(actions);
    }

    card.append(cardHeader, cardBody);

    return card;
}

// --- Order searching ---

function getMatchingOrders(orders, query) {
    const normalizedQuery = query.trim().toLowerCase();

    if (!normalizedQuery) {
        return orders;
    }

    return orders.filter(function (order) {
        const orderIdMatches = String(order.id || '')
            .toLowerCase()
            .includes(normalizedQuery);

        const customerNameMatches = String(order.customerName || '')
            .toLowerCase()
            .includes(normalizedQuery);

        const customerEmailMatches = String(order.customerEmail || '')
            .toLowerCase()
            .includes(normalizedQuery);

        const items = Array.isArray(order.items) ? order.items : [];

        const bookTitleMatches = items.some(function (item) {
            return String(item.title || '')
                .toLowerCase()
                .includes(normalizedQuery);
        });

        // "cancellation requested", "cancelled", "denied", or the reason given.
        const cancellationMatches = Boolean(order.cancellation) && (
            getOrderStatusLabel(order).toLowerCase().includes(normalizedQuery) ||
            String(order.cancellation.reason || '').toLowerCase().includes(normalizedQuery));

        return orderIdMatches ||
            customerNameMatches ||
            customerEmailMatches ||
            bookTitleMatches ||
            cancellationMatches;
    });
}

// --- Order status filter (Admin's All / Cancel Requests / Cancelled / Orders) ---

// 'requests' keeps requests waiting for review, 'cancelled' keeps accepted
// cancellations (some or all books), and 'orders' keeps every order that still
// has books sold.
function filterOrdersByStatus(orders, filter) {
    if (filter === 'requests') return orders.filter(isCancellationPending);
    if (filter === 'cancelled') return orders.filter(isCancellationApproved);
    if (filter === 'orders') {
        return orders.filter(function (order) {
            return !(isCancellationApproved(order) && isWholeOrderCancellation(order));
        });
    }
    return orders;
}

function getStatusFilterEmptyMessage(filter) {
    if (filter === 'requests') return 'No cancellation requests are waiting for review.';
    if (filter === 'cancelled') return 'No orders have been cancelled.';
    if (filter === 'orders') return 'Every order has been cancelled.';
    return '';
}

// emptyMessage (optional) replaces "No orders match your search." when the
// list is empty for another reason, such as the status filter. allOrders
// (optional) is the full history. showCancellationTally (Admin portal only)
// adds each customer's cancellation tally. onCancellationDecision (optional)
// adds Accept / Deny to pending requests.
function renderOrderHistory(orders, hasOrders, { orderHistoryList, orderHistoryEmpty, orderExportButton, emptyMessage, allOrders, showCancellationTally, onCancellationDecision }) {
    orderHistoryList.innerHTML = '';
    const history = allOrders || orders;

    orders.forEach(function (order) {
        orderHistoryList.appendChild(createOrderCard(order, {
            cancellationTally: showCancellationTally ? getCancellationTally(history, order.customerId) : undefined,
            onCancellationDecision: onCancellationDecision
        }));
    });

    if (orders.length === 0) {
        orderHistoryEmpty.textContent = !hasOrders
            ? 'No completed orders are available.'
            : emptyMessage || 'No orders match your search.';
    }

    orderHistoryEmpty.classList.toggle('d-none', orders.length > 0);
    orderExportButton.disabled = orders.length === 0;
}

// --- Customer recommendations ---

// Best-selling books a customer can buy now, most copies sold first. The page
// decides how to display them.
function getCustomerBestSellers(orders, books, limit) {
    // Rank all sales first; resolve/filter current sellable books before taking
    // the limit, so deleted/inactive titles do not leave avoidable recommendation gaps.
    const rankedItems = getBestSellingItems(orders);

    return rankedItems
        .map(function (item) {
            let book = null;

            if (item.bookId !== null) {
                book = books.find(function (book) {
                    return book.id === item.bookId;
                });
            }

            if (!book && item.bookId === null) {
                book = books.find(function (book) {
                    return book.title === item.title;
                });
            }

            if (!book || book.status !== 'Active' || isBookOutOfStock(book)) {
                return null;
            }

            return {
                book: book,
                quantitySold: item.quantity
            };
        })
        .filter(function (recommendation) {
            return recommendation !== null;
        })
        .slice(0, limit);
}

// --- Admin dashboard ---

function statCard(label, value) {
    return `
        <div class="col">
            <div class="card text-center h-100">
                <div class="card-body">
                    <div class="fs-4 fw-bold">${value}</div>
                    <div class="text-muted small">${label}</div>
                </div>
            </div>
        </div>
    `;
}

async function renderStats(books, { statsSummaryRow, lowStockList, bestSellersList }) {
    // Catalog stats can remain available when order loading fails. Sales metrics
    // must show Unavailable rather than report a misleading zero.
    const totalInventoryValue = books.reduce(function (sum, book) {
        return sum + book.price * book.inventory;
    }, 0);

    const lowStockBooks = books.filter(function (book) {
        return book.status === 'Active' &&
            (isBookOutOfStock(book) || isBookLowStock(book));
    }).sort(function (a, b) {
        // Fewest copies first; titles break ties.
        if (a.inventory !== b.inventory) {
            return a.inventory - b.inventory;
        }

        return a.title.localeCompare(b.title);
    });

    const outOfStockBooks = books.filter(isBookOutOfStock);

    let orders = [];
    let reportError = false;
    statsSummaryRow.innerHTML = statCard('Sales reports', 'Loading...');
    bestSellersList.innerHTML = '';
    try {
        orders = await loadOrdersFromApi();
    } catch (error) {
        reportError = true;
    }
    // Accepted cancellations refund part or all of an order, so their refunds
    // leave the sales totals. Pending and denied requests are still sales.
    function kept(order, field, refundField) {
        const refund = isCancellationApproved(order) ? order.cancellation[refundField] : 0;
        return getOrderTotals(order)[field] - refund;
    }
    const ordersPlaced = orders.length;
    const revenue = orders.reduce(function (sum, order) { return sum + kept(order, 'subtotal', 'refundSubtotal'); }, 0);
    const taxCollected = orders.reduce(function (sum, order) { return sum + kept(order, 'tax', 'refundTax'); }, 0);
    const charged = orders.reduce(function (sum, order) { return sum + kept(order, 'total', 'refundTotal'); }, 0);
    const refunded = orders.reduce(function (sum, order) {
        return sum + (isCancellationApproved(order) ? order.cancellation.refundTotal : 0);
    }, 0);
    const pendingRequests = orders.filter(isCancellationPending).length;

    const bestSellers = getBestSellingItems(orders, 5);

    statsSummaryRow.innerHTML =
        statCard('Total Inventory Value', currencyFormatter.format(totalInventoryValue)) +
        statCard('Low Stock Items', lowStockBooks.length) +
        statCard('Out of Stock Items', outOfStockBooks.length) +
        statCard('Orders Placed', reportError ? 'Unavailable' : ordersPlaced) +
        statCard('Revenue (before tax, after refunds)', reportError ? 'Unavailable' : currencyFormatter.format(revenue)) +
        statCard('Sales Tax Collected (after refunds)', reportError ? 'Unavailable' : currencyFormatter.format(taxCollected)) +
        statCard('Total Charged (including tax, after refunds)', reportError ? 'Unavailable' : currencyFormatter.format(charged)) +
        statCard('Refunds for Cancelled Orders', reportError ? 'Unavailable' : currencyFormatter.format(refunded)) +
        statCard('Cancellation Requests Waiting', reportError ? 'Unavailable' : pendingRequests);

    lowStockList.innerHTML = lowStockBooks.length
        ? lowStockBooks.map(function (book) {
            return `<li class="list-group-item d-flex justify-content-between">
                <span class="low-stock-title">${escapeBookHtml(book.title)}</span>
                <span class="text-muted">
                    ${isBookOutOfStock(book) ? 'Out of stock &middot; ' : ''}${book.inventory} left
                </span>
            </li>`;
        }).join('')
        : '<li class="list-group-item text-muted">No low-stock items.</li>';

    bestSellersList.innerHTML = reportError
        ? '<li class="list-group-item text-danger">Unable to load sales reports. Refresh to retry.</li>'
        : bestSellers.length
            ? bestSellers.map(function (item) {
                return `<li class="list-group-item d-flex justify-content-between">
                <span>${escapeBookHtml(item.title)}</span><span class="text-muted">${item.quantity} sold</span>
            </li>`;
            }).join('')
            : '<li class="list-group-item text-muted">No orders yet.</li>';
}

