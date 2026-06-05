// ModelessDlg.cpp : implementation file
//

#include "stdafx.h"
#include "ModelessDlg.h"
#include "afxdialogex.h"
#include "crxedcds.h"
extern CModelessDlg *m_pDialog;
// CModelessDlg dialog

IMPLEMENT_DYNAMIC(CModelessDlg, CAdUiBaseDialog)

CModelessDlg::CModelessDlg(CWnd* pParent /*=NULL*/)
	: CAdUiBaseDialog(CModelessDlg::IDD, pParent)
{

}

CModelessDlg::~CModelessDlg()
{
	int  asda= 1;
}
BOOL CModelessDlg::OnInitDialog()
{
	CAdUiBaseDialog::OnInitDialog();


	return TRUE;  // return TRUE unless you set the focus to a control
	// EXCEPTION: OCX Property Pages should return FALSE
}
void CModelessDlg::DoDataExchange(CDataExchange* pDX)
{
	CDialog::DoDataExchange(pDX);
	DDX_Control(pDX, IDC_EDIT_STX, m_editStx);
}


BEGIN_MESSAGE_MAP(CModelessDlg, CCRxUiBaseDialog)
	ON_BN_CLICKED(IDC_BUTTON_PICK_ST, &CModelessDlg::OnBnClickedButtonPickSt)
	ON_BN_CLICKED(IDCANCEL, &CModelessDlg::OnBnClickedCancel)
END_MESSAGE_MAP()


// CModelessDlg message handlers


void CModelessDlg::OnBnClickedButtonPickSt()
{
	// TODO: Add your control notification handler code here
}


void CModelessDlg::OnBnClickedCancel()
{
	CDialog::OnClose();
	// 销毁对话框
	DestroyWindow();

	// TODO: Add your control notification handler code here
}


void CModelessDlg::PostNcDestroy()
{
	// TODO: Add your specialized code here and/or call the base class
	// 释放非模态对话框的内存
	delete this;
	if (m_pDialog != NULL)
	{
		m_pDialog = NULL;
	}
	CDialog::PostNcDestroy();
}
