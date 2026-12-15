import { HttpClient, HttpErrorResponse, HttpHeaders, HttpParams } from '@angular/common/http'
import { inject, Injectable } from '@angular/core'
import { firstValueFrom, retry, throwError, TimeoutError, timeout, timer } from 'rxjs'
import {
  Cart,
  Order,
  OrderPage,
  Product,
  ProductPage,
  StoreApiError,
} from './store-models'
import { environment } from '../environments/environment'

interface ProblemDetails {
  title?: string
  detail?: string
  data?: unknown
}

@Injectable({ providedIn: 'root' })
export class StoreApiService {
  private readonly http = inject(HttpClient)

  listProducts(params: URLSearchParams): Promise<ProductPage> {
    return this.request<ProductPage>('GET', '/products', undefined, params)
  }

  getProduct(id: string): Promise<Product> {
    return this.request<Product>('GET', `/products/${encodeURIComponent(id)}`)
  }

  getCart(): Promise<Cart> {
    return this.request<Cart>('GET', '/cart')
  }

  changeCart(productId: string, quantity: number | null, requestId: string): Promise<Cart> {
    return this.request<Cart>('PUT', '/cart/lines', { productId, quantity, requestId })
  }

  acceptCartChanges(requestId: string): Promise<Cart> {
    return this.request<Cart>('POST', '/cart/accept-changes', { requestId })
  }

  checkout(orderId: string): Promise<Order> {
    return this.request<Order>('POST', '/checkout', { orderId })
  }

  listOrders(params: URLSearchParams): Promise<OrderPage> {
    return this.request<OrderPage>('GET', '/orders', undefined, params)
  }

  private request<T>(
    method: string,
    path: string,
    body?: unknown,
    query?: URLSearchParams,
  ): Promise<T> {
    let params = new HttpParams()
    query?.forEach((value, key) => {
      params = params.append(key, value)
    })

    return firstValueFrom(this.http.request<T>(method, `${environment.apiBaseUrl.replace(/\/$/, '')}${path}`, {
      body,
      headers: new HttpHeaders({ 'X-User-Id': this.getUserId() }),
      params,
    }).pipe(
      timeout({ first: 10_000 }),
      retry({
        count: 2,
        delay: (error: unknown, retryCount: number) => {
          if (!this.isTransient(error)) {
            return throwError(() => error)
          }
          return timer(250 * 2 ** (retryCount - 1))
        },
      }),
    )).catch((error: unknown) => {
      throw this.toApiError(error)
    })
  }

  private isTransient(error: unknown): boolean {
    return error instanceof TimeoutError
      || (error instanceof HttpErrorResponse
        && (error.status === 0 || [502, 503, 504].includes(error.status)))
  }

  private toApiError(error: unknown): StoreApiError {
    if (error instanceof HttpErrorResponse) {
      const problem = this.asProblemDetails(error.error)
      const message = problem?.detail
        ?? problem?.title
        ?? `Request failed (HTTP ${error.status}).`
      return new StoreApiError(message, error.status, problem?.data)
    }

    return new StoreApiError(
      error instanceof Error ? `Could not reach the store API: ${error.message}` : 'Could not reach the store API.',
      0,
    )
  }

  private asProblemDetails(value: unknown): ProblemDetails | null {
    if (value === null || typeof value !== 'object' || Array.isArray(value)) {
      return null
    }

    const body = value as Record<string, unknown>
    return {
      title: typeof body['title'] === 'string' ? body['title'] : undefined,
      detail: typeof body['detail'] === 'string' ? body['detail'] : undefined,
      data: body['data'],
    }
  }

  private getUserId(): string {
    const savedUserId = localStorage.getItem('ipl-store-user')
    if (savedUserId) return savedUserId

    const userId = `fan-${crypto.randomUUID()}`
    localStorage.setItem('ipl-store-user', userId)
    return userId
  }
}
