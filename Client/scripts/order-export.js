// Order CSV transformation and download. Catalog import/export is not implemented here.
// Depends on reporting.js for readable order dates.

// --- CSV transformation and download formatting ---

function escapeCsvValue(value) {
    const stringValue = String(value ?? '');
    const escapedValue = stringValue.replace(/"/g, '""');

    return '"' + escapedValue + '"';
}

// Preserve identifiers/numeric-looking titles as text when opened in Excel.
// This is spreadsheet display formatting, not catalog CSV serialization.
function preserveExcelText(value) {
    const stringValue = String(value ?? '');

    if (!stringValue) {
        return '';
    }

    const escapedValue = stringValue.replace(/"/g, '""');
    return '="' + escapedValue + '"';
}

// Customer-written text that starts like a formula would run as one in Excel;
// a leading apostrophe makes Excel show it as plain text.
function neutralizeSpreadsheetFormula(value) {
    const stringValue = String(value ?? '');
    return /^(?:\s*[=+\-@]|[\t\r\n])/.test(stringValue) ? "'" + stringValue : stringValue;
}

function buildOrderCsv(orders) {
    // Flatten each nested order item into its own spreadsheet row while
    // repeating the order and customer columns for filtering in Excel.
    const rows = [
        [
            'Order ID',
            'Date',
            'Customer Name',
            'Customer Email',
            'Book ID',
            'Title',
            'Quantity',
            'Unit Price',
            'Line Total',
            'Order Total (including tax)',
            'Order Subtotal',
            'Sales Tax Rate',
            'Sales Tax',
            'Status',
            'Cancellation Requested',
            'Cancellation Decided',
            'Cancellation Decided By',
            'Cancellation Reason',
            'Cancellation Comments',
            'Cancelled Books',
            'Refund Total (accepted cancellations)',
            'Payment Method', 'Customer Account ID', 'Regular Unit Price', 'Promotion', 'Promotion Savings', 'Rewards Discount', 'Points Redeemed', 'Points Earned'
        ]
    ];

    orders.forEach(function (order) {
        const cancellation = order.cancellation || null;
        const items = Array.isArray(order.items) && order.items.length > 0
            ? order.items
            : [null];

        items.forEach(function (item) {
            const quantity = !item
                ? ''
                : Number.isInteger(item.quantity) && item.quantity > 0
                    ? item.quantity
                    : 1;

            const unitPrice = item && typeof item.price === 'number'
                ? item.price
                : '';

            const lineTotal = quantity !== '' && unitPrice !== ''
                ? quantity * unitPrice
                : '';

            rows.push([
                preserveExcelText(order.id),
                formatOrderDate(order.date),
                neutralizeSpreadsheetFormula(order.customerName || ''),
                neutralizeSpreadsheetFormula(order.customerEmail || ''),
                item ? item.bookId || '' : '',
                item ? preserveExcelText(item.title) : '',
                quantity,
                unitPrice,
                lineTotal,
                typeof order.total === 'number' ? order.total : '',
                getOrderTotals(order).subtotal,
                getOrderTotals(order).taxRate,
                getOrderTotals(order).tax,
                getOrderStatusLabel(order),
                cancellation ? formatOrderDate(cancellation.requestedAt) : '',
                cancellation && cancellation.decidedAt ? formatOrderDate(cancellation.decidedAt) : '',
                cancellation ? neutralizeSpreadsheetFormula(cancellation.decidedBy || '') : '',
                cancellation ? neutralizeSpreadsheetFormula(cancellation.reason) : '',
                cancellation ? neutralizeSpreadsheetFormula(cancellation.comments || '') : '',
                cancellation ? neutralizeSpreadsheetFormula(formatCancelledItems(order)) : '',
                isCancellationApproved(order) ? cancellation.refundTotal : '',
                order.paymentMethod || '', order.customerId || '', item?.regularPrice ?? item?.price ?? '',
                neutralizeSpreadsheetFormula(item?.promotionName || ''), order.promotionSavings || 0, order.rewardDiscount || 0, order.pointsRedeemed || 0, order.pointsEarned || 0
            ]);
        });
    });

    return rows
        .map(function (row) {
            return row.map(escapeCsvValue).join(',');
        })
        .join('\r\n');
}

// --- Browser download ---
// Export only the supplied (currently displayed/filtered) order collection.
function downloadOrderCsv(orders) {
    const csv = buildOrderCsv(orders);
    const blob = new Blob(
        ['\uFEFF', csv],
        { type: 'text/csv;charset=utf-8;' }
    );

    const downloadUrl = URL.createObjectURL(blob);
    const downloadLink = document.createElement('a');

    downloadLink.href = downloadUrl;
    downloadLink.download = 'order-history.csv';
    downloadLink.click();

    URL.revokeObjectURL(downloadUrl);
}

