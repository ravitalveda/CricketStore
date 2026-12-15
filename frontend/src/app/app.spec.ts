import { TestBed } from '@angular/core/testing'
import { App } from './app'
import { StoreApiService } from './store-api.service'
import { Cart, ProductPage, StoreApiError } from './store-models'

describe('IPL storefront', () => {
  const products: ProductPage = {
    totalCount: 2,
    nextToken: null,
    items: [
      {
        id: 'mi-jersey',
        name: 'Mumbai Indians Home Jersey',
        type: 'Jersey',
        franchise: 'Mumbai Indians',
        description: 'Official match-day jersey.',
        price: 1999,
        stock: 50,
        version: 1,
        availabilityLabel: 'In stock',
      },
      {
        id: 'kkr-photo',
        name: 'KKR Signed Team Photograph',
        type: 'SignedPhotograph',
        franchise: 'Kolkata Knight Riders',
        description: 'Limited-edition photograph.',
        price: 4999,
        stock: 0,
        version: 1,
        availabilityLabel: 'Out of stock',
      },
    ],
  }
  const emptyCart: Cart = { lines: [], total: 0, requiresAcceptance: false }
  let api: jest.Mocked<Pick<
    StoreApiService,
    'listProducts' | 'getCart' | 'changeCart' | 'getProduct' | 'acceptCartChanges' | 'checkout' | 'listOrders'
  >>

  beforeEach(() => {
    api = {
      listProducts: jest.fn(),
      getCart: jest.fn(),
      changeCart: jest.fn(),
      getProduct: jest.fn(),
      acceptCartChanges: jest.fn(),
      checkout: jest.fn(),
      listOrders: jest.fn(),
    }
    api.listProducts.mockResolvedValue(products)
    api.getCart.mockResolvedValue(emptyCart)
    TestBed.configureTestingModule({
      imports: [App],
      providers: [{ provide: StoreApiService, useValue: api }],
    })
  })

  it('shows catalogue prices and disables adding out-of-stock products', async () => {
    const fixture = TestBed.createComponent(App)
    await fixture.whenStable()
    fixture.detectChanges()

    expect(fixture.nativeElement.textContent).toContain('₹1,999.00')
    const addPhoto = fixture.nativeElement.querySelector(
      'button[aria-label="Add KKR Signed Team Photograph to cart"]',
    ) as HTMLButtonElement
    expect(addPhoto.disabled).toBe(true)
  })

  it('announces stock conflicts with the failing product and available quantity', async () => {
    api.changeCart.mockRejectedValue(new StoreApiError(
      'Insufficient stock',
      409,
      { productName: 'KKR Signed Team Photograph', requested: 2, available: 1 },
    ))
    const fixture = TestBed.createComponent(App)
    await fixture.whenStable()

    fixture.componentInstance.changeCartLine('kkr-photo', 2)
    await fixture.whenStable()
    fixture.detectChanges()

    expect(fixture.nativeElement.querySelector('[role="alert"]')?.textContent)
      .toContain('KKR Signed Team Photograph')
  })
})
