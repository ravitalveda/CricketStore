import { CurrencyPipe, DatePipe, NgClass, registerLocaleData } from '@angular/common'
import { Component, computed, signal } from '@angular/core'
import { FormsModule } from '@angular/forms'
import localeEnIn from '@angular/common/locales/en-IN'
import { StoreApiService } from './store-api.service'
import {
  Cart,
  Order,
  Product,
  ProductPage,
  ProductType,
  StoreApiError,
} from './store-models'

type StoreView = 'shop' | 'cart' | 'orders'

registerLocaleData(localeEnIn)

@Component({
  selector: 'app-root',
  standalone: true,
  imports: [CurrencyPipe, DatePipe, FormsModule, NgClass],
  templateUrl: './app.html',
})
export class App {
  readonly view = signal<StoreView>('shop')
  readonly products = signal<ProductPage | null>(null)
  readonly cart = signal<Cart | null>(null)
  readonly orders = signal<Order[]>([])
  readonly ordersNextToken = signal<string | null>(null)
  readonly orderToken = signal('')
  readonly orderTokenHistory = signal<string[]>([])
  readonly selectedProduct = signal<Product | null>(null)
  readonly searchText = signal('')
  readonly search = signal('')
  readonly type = signal<ProductType | ''>('')
  readonly franchise = signal('')
  readonly productToken = signal('')
  readonly productTokenHistory = signal<string[]>([])
  readonly orderFrom = signal('')
  readonly orderTo = signal('')
  readonly isLoading = signal(false)
  readonly isCartLoading = signal(true)
  readonly isWorking = signal(false)
  readonly error = signal('')
  readonly notice = signal('')
  readonly retryAction = signal<(() => Promise<void>) | null>(null)
  readonly workingKey = signal('')
  readonly cartCount = computed(() =>
    this.cart()?.lines.reduce((total, line) => total + line.quantity, 0) ?? 0)
  readonly franchises = [
    'Chennai Super Kings',
    'Kolkata Knight Riders',
    'Mumbai Indians',
    'Royal Challengers Bengaluru',
  ]

  private readonly pendingKeys = new Set<string>()
  private checkoutId: string | null = null

  constructor(private readonly api: StoreApiService) {
    void this.loadProducts()
    void this.loadCart()
  }

  async loadProducts(): Promise<void> {
    this.isLoading.set(true)
    const params = new URLSearchParams({ pageSize: '8' })
    if (this.search()) params.set('search', this.search())
    if (this.type()) params.set('type', this.type())
    if (this.franchise()) params.set('franchise', this.franchise())
    if (this.productToken()) params.set('continuationToken', this.productToken())

    try {
      this.products.set(await this.api.listProducts(params))
      this.error.set('')
      this.retryAction.set(null)
    } catch (error: unknown) {
      this.showError(error)
      this.retryAction.set(() => this.loadProducts())
    } finally {
      this.isLoading.set(false)
    }
  }

  async loadCart(): Promise<void> {
    this.isCartLoading.set(true)
    try {
      this.cart.set(await this.api.getCart())
      this.error.set('')
      this.retryAction.set(null)
    } catch (error: unknown) {
      this.showError(error)
      this.retryAction.set(() => this.loadCart())
    } finally {
      this.isCartLoading.set(false)
    }
  }

  applyFilters(): void {
    this.search.set(this.searchText().trim())
    this.resetProductPagination()
    void this.loadProducts()
  }

  changeType(value: string): void {
    this.type.set(value as ProductType | '')
    this.applyFilters()
  }

  changeFranchise(value: string): void {
    this.franchise.set(value)
    this.applyFilters()
  }

  goToNextProducts(): void {
    const nextToken = this.products()?.nextToken
    if (!nextToken) return
    this.productTokenHistory.update((tokens) => [...tokens, this.productToken()])
    this.productToken.set(nextToken)
    void this.loadProducts()
  }

  goToPreviousProducts(): void {
    const history = this.productTokenHistory()
    if (history.length === 0) return
    this.productToken.set(history[history.length - 1])
    this.productTokenHistory.set(history.slice(0, -1))
    void this.loadProducts()
  }

  showProduct(product: Product): void {
    this.selectedProduct.set(product)
    void this.api.getProduct(product.id).then((freshProduct) => {
      if (this.selectedProduct()?.id === freshProduct.id) {
        this.selectedProduct.set(freshProduct)
      }
    }).catch((error: unknown) => this.error.set(this.messageFor(error)))
  }

  closeProduct(): void {
    this.selectedProduct.set(null)
  }

  closeModalOnBackdrop(event: MouseEvent): void {
    if (event.target === event.currentTarget) this.closeProduct()
  }

  addProduct(product: Product): void {
    const quantity = (this.cart()?.lines.find((line) => line.productId === product.id)?.quantity ?? 0) + 1
    this.changeCartLine(product.id, quantity)
  }

  changeCartLine(productId: string, quantity: number | null): void {
    const requestId = crypto.randomUUID()
    void this.runAction(`cart-${productId}`, async () => {
      this.cart.set(await this.api.changeCart(productId, quantity, requestId))
      this.notice.set(quantity === null ? 'Removed from your cart.' : 'Cart updated.')
      await this.loadProducts()
    })
  }

  acceptCartChanges(): void {
    const requestId = crypto.randomUUID()
    void this.runAction('accept-changes', async () => {
      this.cart.set(await this.api.acceptCartChanges(requestId))
      this.notice.set('Updated prices and stock have been accepted.')
      await this.loadProducts()
    })
  }

  checkout(): void {
    this.checkoutId ??= crypto.randomUUID()
    const orderId = this.checkoutId
    void this.runAction('checkout', async () => {
      const order = await this.api.checkout(orderId)
      this.checkoutId = null
      this.cart.set({ lines: [], total: 0, requiresAcceptance: false })
      this.notice.set(`Order ${order.id.slice(0, 8)} confirmed. Thank you!`)
      this.orderToken.set('')
      this.orderTokenHistory.set([])
      this.view.set('orders')
      await this.loadOrders('')
      await this.loadProducts()
    })
  }

  async loadOrders(token = this.orderToken()): Promise<void> {
    this.isLoading.set(true)
    const params = new URLSearchParams({ pageSize: '20' })
    if (this.orderFrom()) {
      params.set('from', new Date(`${this.orderFrom()}T00:00:00`).toISOString())
    }
    if (this.orderTo()) {
      params.set('to', new Date(`${this.orderTo()}T23:59:59.999`).toISOString())
    }
    if (token) params.set('continuationToken', token)

    try {
      const page = await this.api.listOrders(params)
      this.orders.set(page.items)
      this.ordersNextToken.set(page.nextToken)
      this.error.set('')
      this.retryAction.set(null)
    } catch (error: unknown) {
      this.showError(error)
      this.retryAction.set(() => this.loadOrders(token))
    } finally {
      this.isLoading.set(false)
    }
  }

  openOrders(): void {
    this.view.set('orders')
    void this.loadOrders('')
  }

  changeOrderDates(from: string, to: string): void {
    this.orderFrom.set(from)
    this.orderTo.set(to)
    this.orderToken.set('')
    this.orderTokenHistory.set([])
  }

  applyOrderDates(): void {
    this.orderToken.set('')
    this.orderTokenHistory.set([])
    void this.loadOrders('')
  }

  goToNextOrders(): void {
    const nextToken = this.ordersNextToken()
    if (!nextToken) return
    this.orderTokenHistory.update((tokens) => [...tokens, this.orderToken()])
    this.orderToken.set(nextToken)
    void this.loadOrders(nextToken)
  }

  goToPreviousOrders(): void {
    const history = this.orderTokenHistory()
    if (history.length === 0) return
    const previousToken = history[history.length - 1]
    this.orderTokenHistory.set(history.slice(0, -1))
    this.orderToken.set(previousToken)
    void this.loadOrders(previousToken)
  }

  retry(): void {
    const action = this.retryAction()
    if (action) void this.runAction('retry', action)
  }

  teamInitial(value: string): string {
    const words = value.split(' ').filter((word) =>
      !['the', 'home', 'team', 'jersey', 'cap', 'flag', 'signed', 'photograph'].includes(word.toLowerCase()))
    return words.slice(0, 2).map((word) => word[0]).join('').toUpperCase() || 'IPL'
  }

  visualClass(product: Product): string {
    switch (product.type) {
      case 'Jersey': return 'visual-0'
      case 'Cap': return 'visual-1'
      case 'Flag': return 'visual-2'
      default: return 'visual-3'
    }
  }

  visualClassForId(productId: string): string {
    return `visual-${productId.length % 4}`
  }

  private resetProductPagination(): void {
    this.productToken.set('')
    this.productTokenHistory.set([])
  }

  private async runAction(key: string, action: () => Promise<void>): Promise<void> {
    if (this.isWorking() || this.pendingKeys.has(key)) return
    this.pendingKeys.add(key)
    this.workingKey.set(key)
    this.isWorking.set(true)
    this.error.set('')
    this.notice.set('')
    this.retryAction.set(null)
    try {
      await action()
    } catch (error: unknown) {
      this.showError(error)
      this.retryAction.set(action)
    } finally {
      this.pendingKeys.delete(key)
      this.workingKey.set('')
      this.isWorking.set(false)
    }
  }

  private showError(error: unknown): void {
    this.error.set(this.messageFor(error))
  }

  private messageFor(error: unknown): string {
    if (!(error instanceof StoreApiError)) {
      return error instanceof Error ? error.message : 'Something went wrong. Please try again.'
    }

    if (error.status === 409) {
      const details = this.asRecord(error.data)
      const failuresValue = details?.['failures']
      const failures = Array.isArray(failuresValue)
        ? failuresValue.filter((failure): failure is CheckoutFailure => this.isCheckoutFailure(failure))
        : []
      if (failures.length > 0) {
        const lines = failures.map((failure) =>
          `${failure.productName}: requested ${failure.requested}, only ${failure.available} available.`)
        return `${error.message} ${lines.join(' ')} Your cart has been kept safe.`
      }
      const productName = details?.['productName']
      const requested = details?.['requested']
      const available = details?.['available']
      if (typeof productName === 'string'
        && typeof requested === 'number'
        && typeof available === 'number') {
        return `${error.message} ${productName}: requested ${requested}, only ${available} available.`
      }
      return `${error.message} Your cart has been kept safe.`
    }
    if (error.status === 412) return `${error.message} Refresh and try again.`
    if (error.status === 429) return `${error.message} Please wait before retrying.`
    return error.message
  }

  private isCheckoutFailure(value: unknown): value is CheckoutFailure {
    const failure = this.asRecord(value)
    return typeof failure?.['productName'] === 'string'
      && typeof failure['requested'] === 'number'
      && typeof failure['available'] === 'number'
  }

  private asRecord(value: unknown): Record<string, unknown> | null {
    return value !== null && typeof value === 'object' && !Array.isArray(value)
      ? value as Record<string, unknown>
      : null
  }
}

interface CheckoutFailure {
  productName: string
  requested: number
  available: number
}
