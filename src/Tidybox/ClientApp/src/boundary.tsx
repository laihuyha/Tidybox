import { Component, type ReactNode } from 'react'
import { Icon } from './ui'

// One screen failing to render keeps the rail and the other screens usable instead of a blank page.
export class ScreenBoundary extends Component<{ children: ReactNode }, { failed: boolean }> {
  state = { failed: false }

  static getDerivedStateFromError() {
    return { failed: true }
  }

  componentDidCatch(error: unknown) {
    console.error('Screen failed to render', error)
  }

  render() {
    if (!this.state.failed) return this.props.children
    return (
      <p className="notice error" role="alert">
        <Icon name="alert" />
        <span>
          Màn này gặp lỗi khi hiển thị. Các màn khác vẫn dùng được.{' '}
          <button type="button" className="text" onClick={() => location.reload()}>Tải lại trang</button>
        </span>
      </p>
    )
  }
}
