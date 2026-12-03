// Shared currency formatting, promotional pricing, catalog availability display, and cover image fallback.

// --- Display configuration and input checks ---

const currencyFormatter = new Intl.NumberFormat('en-US', {
    style: 'currency',
    currency: 'USD',
    minimumFractionDigits: 2
});

const LOW_STOCK_THRESHOLD = 5;
const SALES_TAX_RATE = 0.10;

function isValidBookPrice(price) {
    return Number.isFinite(price) && price >= 0 && price <= 1_000_000 && price === Number(price.toFixed(2));
}

// --- Purchase previews and saved-order totals ---
// Preview only; the API calculates and saves the authoritative purchase totals.
function calculatePurchaseTotals(subtotal) {
    const subtotalCents = Math.round((subtotal + Number.EPSILON) * 100);
    const taxCents = Math.round(subtotalCents * SALES_TAX_RATE);
    return {
        subtotal: subtotalCents / 100, taxRate: SALES_TAX_RATE,
        tax: taxCents / 100, total: (subtotalCents + taxCents) / 100
    };
}

function formatPurchaseTotals(totals) {
    return 'Subtotal: ' + currencyFormatter.format(totals.subtotal) +
        ' · Sales tax (' + Math.round(totals.taxRate * 100) + '%): ' +
        currencyFormatter.format(totals.tax) +
        ' · Total: ' + currencyFormatter.format(totals.total);
}

// Dedicated customer-facing rows keep tax visible before and after purchase.
function renderPurchaseTotals(prefix, totals) {
    document.getElementById(prefix + 'Subtotal').textContent = currencyFormatter.format(totals.subtotal);
    document.getElementById(prefix + 'TaxLabel').textContent =
        'Sales tax (' + Math.round(totals.taxRate * 100) + '%)';
    document.getElementById(prefix + 'Tax').textContent = currencyFormatter.format(totals.tax);
    document.getElementById(prefix + 'Total').textContent = currencyFormatter.format(totals.total);
}

function getOrderTotals(order) {
    // Older completed orders were not taxed. Do not recalculate history.
    return {
        subtotal: order.subtotal ?? order.total ?? 0,
        taxRate: order.taxRate ?? 0, tax: order.tax ?? 0, total: order.total ?? 0
    };
}

// --- Promotional pricing ---
// The API sets salePrice only while a promotion applies to the book. Customer
// pages show and submit this price; the admin portal edits the regular price.

function isBookOnSale(book) {
    return book.salePrice != null && book.salePrice < book.price;
}

function getBookPrice(book) {
    return isBookOnSale(book) ? book.salePrice : book.price;
}

// Sale price with the regular price struck through. Numbers only, so safe as HTML.
function formatBookPriceHtml(book) {
    const member = book.memberPrice != null && !book.memberEligible
        ? `<small class="member-price-note d-block">Member price ${currencyFormatter.format(book.memberPrice)} · sign in</small>` : '';
    const applied = book.memberOfferApplied ? '<small class="member-price-note d-block">Member benefit applied</small>' : '';
    const price = isBookOnSale(book)
        ? `<span class="sale-price">${currencyFormatter.format(book.salePrice)}</span> <s class="regular-price">${currencyFormatter.format(book.price)}</s>`
        : currencyFormatter.format(book.price);
    return price + member + applied;
}

// "10% off" badge shown beside a sale price; empty when the book is not on sale.
// Numbers only, so safe as HTML.
function formatSaleBadgeHtml(book) {
    if (!isBookOnSale(book)) return '';
    const percentOff = Math.round((1 - book.salePrice / book.price) * 100);
    return ` <span class="badge ${book.memberOfferApplied ? 'member-badge' : 'promo-badge'} ms-1">${book.memberOfferApplied ? 'Member benefit · ' : 'Sale · '}${percentOff}% off</span>`;
}

// --- Stock display rules ---

function isBookOutOfStock(book) {
    // Inventory reaching zero always wins. The manual override can only make
    // an otherwise available book unavailable.
    return book.manualStockOverride === true || book.inventory <= 0;
}

function isBookLowStock(book) {
    return book.inventory <= LOW_STOCK_THRESHOLD;
}

function getCustomerAvailability(book) {
    if (book.status !== 'Active') return 'Unavailable';
    if (isBookOutOfStock(book)) return 'Out of stock';
    if (isBookLowStock(book)) return 'Only ' + book.inventory + ' left';
    return 'In stock';
}


// --- Cover image fallback ---
// One capture-phase listener covers every <img> on the page, including ones
// rendered later. Blank 1x1 placeholder images (Open Library's "no cover"
// response) load successfully, so they are caught on load as well as on error.
const COVER_PLACEHOLDER_SRC = 'images/cover-placeholder.svg';

function useCoverPlaceholder(event) {
    const img = event.target;
    if (!(img instanceof HTMLImageElement) || img.src.endsWith(COVER_PLACEHOLDER_SRC)) return;
    if (event.type === 'error' || img.naturalWidth <= 1) img.src = COVER_PLACEHOLDER_SRC;
}

document.addEventListener('error', useCoverPlaceholder, true);
document.addEventListener('load', useCoverPlaceholder, true);

function escapeBookHtml(value) {
    return String(value ?? '').replace(/&/g, '&amp;').replace(/</g, '&lt;').replace(/>/g, '&gt;').replace(/"/g, '&quot;').replace(/'/g, '&#39;');
}
