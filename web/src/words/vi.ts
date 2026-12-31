import type { Words } from './en'

export const vi: Words = {
  signOut: 'Đăng xuất',
  menu: 'Menu',
  nothingForYou: 'Ở đây chưa có gì dành cho bạn. Hãy nhờ người quản lý Slipway cấp vai trò cho bạn.',
  noPage: 'Không có trang này, hoặc trang này không dành cho bạn.',
  toFirstPage: 'Về trang đầu',
  again: 'Thử lại',
  create: 'Thêm',
  update: 'Sửa',
  save: 'Lưu',
  cancel: 'Hủy',
  saved: 'Đã lưu',
  youEntered: (value) => (value ? `Bạn đã nhập: ${value}` : 'Bạn đã để trống ô này.'),
  range: (from, to, total) => `${from}–${to} trong ${total}`,
  wrong: {
    unknown: () => 'Mục này không còn nữa. Hãy tải lại trang.',
    missing: () => 'Chưa nhập.',
    notText: () => 'Có ký tự không lưu được.',
    tooLong: ({ maxLength }) => `Nhập tối đa ${maxLength} ký tự.`,
    taken: () => 'Giá trị này đã được dùng.',
  },
  failed: {
    notAllowed: 'Bạn không có quyền làm việc này.',
    notFound: 'Mục này không còn nữa.',
    changed: 'Người khác vừa sửa mục này. Bạn đang thấy dữ liệu họ đã lưu. Hãy xem lại rồi lưu lần nữa.',
    values: 'Có chỗ nhập chưa đúng.',
    signedOut: 'Bạn đã bị đăng xuất. Hãy đăng nhập lại ở tab mới, rồi quay lại đây và lưu lần nữa.',
    noAnswer: 'Máy chủ không trả lời. Hãy kiểm tra kết nối rồi thử lại.',
    other: 'Có lỗi xảy ra. Hãy thử lại.',
  },
}
