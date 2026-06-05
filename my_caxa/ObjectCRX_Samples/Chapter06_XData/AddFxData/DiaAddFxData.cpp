// DiaAddFxData.cpp : implementation file
//

#include "stdafx.h"
#include "DiaAddFxData.h"
#include "afxdialogex.h"
#include "Resource.h"


// CDiaAddFxData dialog

IMPLEMENT_DYNAMIC(CDiaAddFxData, CDialogEx)

CDiaAddFxData::CDiaAddFxData(CWnd* pParent /*=NULL*/)
	: CDialogEx(CDiaAddFxData::IDD, pParent)
	, m_strValue(_T("caxa"))
	, m_dValue(1.1)
	, m_nInt(1)
	, m_dX(10)
	, m_dY(10)
	, m_dZ(10)
{

}

CDiaAddFxData::~CDiaAddFxData()
{
}

void CDiaAddFxData::DoDataExchange(CDataExchange* pDX)
{
	CDialogEx::DoDataExchange(pDX);
	DDX_Control(pDX, IDC_COMBO_TYPE, m_ctrCombpx);
	DDX_Text(pDX, IDC_EDIT_STR, m_strValue);
	DDX_Control(pDX, IDC_EDIT_INT, m_nValue);
	DDX_Text(pDX, IDC_EDIT_DOUBLE, m_dValue);
	DDX_Text(pDX, IDC_EDIT_INT, m_nInt);
	DDX_Text(pDX, IDC_EDIT_X, m_dX);
	DDX_Text(pDX, IDC_EDIT_Y, m_dY);
	DDX_Text(pDX, IDC_EDIT_Z, m_dZ);
}


BEGIN_MESSAGE_MAP(CDiaAddFxData, CDialogEx)
	ON_BN_CLICKED(IDOK, &CDiaAddFxData::OnBnClickedOk)
	ON_CBN_SELCHANGE(IDC_COMBO_TYPE, &CDiaAddFxData::OnCbnSelchangeComboType)
END_MESSAGE_MAP()

BOOL CDiaAddFxData::OnInitDialog()
{
	CDialogEx::OnInitDialog();

	// TODO:  Add extra initialization here
	m_ctrCombpx.AddString(_T("字符串"));
	m_ctrCombpx.AddString(_T("整数"));
	m_ctrCombpx.AddString(_T("实数"));
	m_ctrCombpx.AddString(_T("坐标"));
	m_ctrCombpx.SetCurSel(m_nType);
	m_nCount = m_nType;

	switch (m_nType)
	{
	case 0:
		GetDlgItem(IDC_STATIC)->ShowWindow(TRUE);
		GetDlgItem(IDC_EDIT_STR)->ShowWindow(TRUE);
		GetDlgItem(IDC_EDIT_INT)->ShowWindow(FALSE);
		GetDlgItem(IDC_EDIT_DOUBLE)->ShowWindow(FALSE);

		GetDlgItem(IDC_EDIT_X)->ShowWindow(FALSE);
		GetDlgItem(IDC_EDIT_Y)->ShowWindow(FALSE);
		GetDlgItem(IDC_EDIT_Z)->ShowWindow(FALSE);
		GetDlgItem(IDC_STATIC_X)->ShowWindow(FALSE);
		GetDlgItem(IDC_STATIC_Y)->ShowWindow(FALSE);
		GetDlgItem(IDC_STATIC_Z)->ShowWindow(FALSE);
		break;
	case 1:
		GetDlgItem(IDC_STATIC)->ShowWindow(TRUE);
		GetDlgItem(IDC_EDIT_STR)->ShowWindow(FALSE);
		GetDlgItem(IDC_EDIT_INT)->ShowWindow(TRUE);
		GetDlgItem(IDC_EDIT_DOUBLE)->ShowWindow(FALSE);

		GetDlgItem(IDC_EDIT_X)->ShowWindow(FALSE);
		GetDlgItem(IDC_EDIT_Y)->ShowWindow(FALSE);
		GetDlgItem(IDC_EDIT_Z)->ShowWindow(FALSE);
		GetDlgItem(IDC_STATIC_X)->ShowWindow(FALSE);
		GetDlgItem(IDC_STATIC_Y)->ShowWindow(FALSE);
		GetDlgItem(IDC_STATIC_Z)->ShowWindow(FALSE);
		break;
	case  2:
		GetDlgItem(IDC_STATIC)->ShowWindow(TRUE);
		GetDlgItem(IDC_EDIT_STR)->ShowWindow(FALSE);
		GetDlgItem(IDC_EDIT_INT)->ShowWindow(FALSE);
		GetDlgItem(IDC_EDIT_DOUBLE)->ShowWindow(TRUE);

		GetDlgItem(IDC_EDIT_X)->ShowWindow(FALSE);
		GetDlgItem(IDC_EDIT_Y)->ShowWindow(FALSE);
		GetDlgItem(IDC_EDIT_Z)->ShowWindow(FALSE);
		GetDlgItem(IDC_STATIC_X)->ShowWindow(FALSE);
		GetDlgItem(IDC_STATIC_Y)->ShowWindow(FALSE);
		GetDlgItem(IDC_STATIC_Z)->ShowWindow(FALSE);
		break;
	case  3:
		GetDlgItem(IDC_STATIC)->ShowWindow(FALSE);
		GetDlgItem(IDC_EDIT_STR)->ShowWindow(FALSE);
		GetDlgItem(IDC_EDIT_INT)->ShowWindow(FALSE);
		GetDlgItem(IDC_EDIT_DOUBLE)->ShowWindow(FALSE);

		GetDlgItem(IDC_EDIT_X)->ShowWindow(TRUE);
		GetDlgItem(IDC_EDIT_Y)->ShowWindow(TRUE);
		GetDlgItem(IDC_EDIT_Z)->ShowWindow(TRUE);
		GetDlgItem(IDC_STATIC_X)->ShowWindow(TRUE);
		GetDlgItem(IDC_STATIC_Y)->ShowWindow(TRUE);
		GetDlgItem(IDC_STATIC_Z)->ShowWindow(TRUE);
		break;
	default:
		break;
	}
	// 设置文本框的默认值
	UpdateData(FALSE);

	return TRUE;  // return TRUE unless you set the focus to a control
	// EXCEPTION: OCX Property Pages should return FALSE
}
// CDiaAddFxData message handlers


void CDiaAddFxData::OnBnClickedOk()
{
	UpdateData(TRUE);
	// TODO: Add your control notification handler code here
	CDialogEx::OnOK();
}


 void CDiaAddFxData::OnCbnSelchangeComboType()
 {
 	int nCount = m_ctrCombpx.GetCurSel();
	m_nCount = nCount;
 	switch (nCount)
 	{
 	case 0:
		GetDlgItem(IDC_STATIC)->ShowWindow(TRUE);
		GetDlgItem(IDC_EDIT_STR)->ShowWindow(TRUE);
		GetDlgItem(IDC_EDIT_INT)->ShowWindow(FALSE);
		GetDlgItem(IDC_EDIT_DOUBLE)->ShowWindow(FALSE);

		GetDlgItem(IDC_EDIT_X)->ShowWindow(FALSE);
		GetDlgItem(IDC_EDIT_Y)->ShowWindow(FALSE);
		GetDlgItem(IDC_EDIT_Z)->ShowWindow(FALSE);
		GetDlgItem(IDC_STATIC_X)->ShowWindow(FALSE);
		GetDlgItem(IDC_STATIC_Y)->ShowWindow(FALSE);
		GetDlgItem(IDC_STATIC_Z)->ShowWindow(FALSE);
 		break;
	case 1:
		GetDlgItem(IDC_STATIC)->ShowWindow(TRUE);
		GetDlgItem(IDC_EDIT_STR)->ShowWindow(FALSE);
		GetDlgItem(IDC_EDIT_INT)->ShowWindow(TRUE);
		GetDlgItem(IDC_EDIT_DOUBLE)->ShowWindow(FALSE);

		GetDlgItem(IDC_EDIT_X)->ShowWindow(FALSE);
		GetDlgItem(IDC_EDIT_Y)->ShowWindow(FALSE);
		GetDlgItem(IDC_EDIT_Z)->ShowWindow(FALSE);
		GetDlgItem(IDC_STATIC_X)->ShowWindow(FALSE);
		GetDlgItem(IDC_STATIC_Y)->ShowWindow(FALSE);
		GetDlgItem(IDC_STATIC_Z)->ShowWindow(FALSE);
		break;
	case  2:
		GetDlgItem(IDC_STATIC)->ShowWindow(TRUE);
		GetDlgItem(IDC_EDIT_STR)->ShowWindow(FALSE);
		GetDlgItem(IDC_EDIT_INT)->ShowWindow(FALSE);
		GetDlgItem(IDC_EDIT_DOUBLE)->ShowWindow(TRUE);

		GetDlgItem(IDC_EDIT_X)->ShowWindow(FALSE);
		GetDlgItem(IDC_EDIT_Y)->ShowWindow(FALSE);
		GetDlgItem(IDC_EDIT_Z)->ShowWindow(FALSE);
		GetDlgItem(IDC_STATIC_X)->ShowWindow(FALSE);
		GetDlgItem(IDC_STATIC_Y)->ShowWindow(FALSE);
		GetDlgItem(IDC_STATIC_Z)->ShowWindow(FALSE);
		break;
	case  3:
		GetDlgItem(IDC_STATIC)->ShowWindow(FALSE);
		GetDlgItem(IDC_EDIT_STR)->ShowWindow(FALSE);
		GetDlgItem(IDC_EDIT_INT)->ShowWindow(FALSE);
		GetDlgItem(IDC_EDIT_DOUBLE)->ShowWindow(FALSE);

		GetDlgItem(IDC_EDIT_X)->ShowWindow(TRUE);
		GetDlgItem(IDC_EDIT_Y)->ShowWindow(TRUE);
		GetDlgItem(IDC_EDIT_Z)->ShowWindow(TRUE);
		GetDlgItem(IDC_STATIC_X)->ShowWindow(TRUE);
		GetDlgItem(IDC_STATIC_Y)->ShowWindow(TRUE);
		GetDlgItem(IDC_STATIC_Z)->ShowWindow(TRUE);
		break;
	default:
		break;
 	}
 	// TODO: Add your control notification handler code here
 }
