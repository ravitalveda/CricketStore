export type ProductType = 'Jersey' | 'Cap' | 'Flag' | 'SignedPhotograph' | 'Other'

export interface Product {
  id: string
  name: string
  type: ProductType
  franchise: string
  description: string
  price: number
  stock: number
  version: number
  availabilityLabel: string
}

export interface ProductPage {
  items: Product[]
  totalCount: number
  nextToken: string | null
}

export interface CartLine {
  productId: string
  productName: string
  quantity: number
  unitPrice: number
  currentUnitPrice: number
  availableStock: number
  priceChanged: boolean
  stockChanged: boolean
  lineTotal: number
}

export interface Cart {
  lines: CartLine[]
  total: number
  requiresAcceptance: boolean
}

export interface OrderLine {
  productId: string
  productName: string
  quantity: number
  unitPrice: number
  lineTotal: number
}

export interface Order {
  id: string
  createdAtUtc: string
  lines: OrderLine[]
  total: number
}

export interface OrderPage {
  items: Order[]
  nextToken: string | null
}

export class StoreApiError extends Error {
  readonly status: number
  readonly data?: unknown

  constructor(
    message: string,
    status: number,
    data?: unknown,
  ) {
    super(message)
    this.name = 'StoreApiError'
    this.status = status
    this.data = data
  }
}
