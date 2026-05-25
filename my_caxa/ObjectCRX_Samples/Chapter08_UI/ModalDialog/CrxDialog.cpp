// CrxDialog.cpp : implementation file
//

#include "stdafx.h"
#include "CrxDialog.h"
#include "afxdialogex.h"
#include "crxedcds.h"

// CCrxDialog dialog

IMPLEMENT_DYNAMIC(CCrxDialog, CAdUiBaseDialog)

CCrxDialog::CCrxDialog(CWnd* pParent /*=NULL*/)
	: CAdUiBaseDialog(CCrxDialog::IDD, pParent)
{

	//  m_strXPT = _T("");
	//  m_strxPT = 0;
	m_strXPT = _T("");
	m_strYPT = _T("");
	m_strZPT = _T("");

}

CCrxDialog::~CCrxDialog()
{
}

void CCrxDialog::DoDataExchange(CDataExchange* pDX)
{
	CDialog::DoDataExchange(pDX);
	DDX_Control(pDX, IDC_EDIT_XPT, m_editXPT);
	DDX_Control(pDX, IDC_EDIT_YPT, m_editYPT);
	DDX_Control(pDX, IDC_EDIT_ZPT, m_editZPT);
	//  DDX_Text(pDX, IDC_EDIT_ZPT, m_strXPT);
}


BEGIN_MESSAGE_MAP(CCrxDialog, CAdUiBaseDialog)
	ON_BN_CLICKED(IDC_BUTTON_POINT, &CCrxDialog::OnClickedButtonPoint)
	ON_EN_KILLFOCUS(IDC_EDIT_XPT, &CCrxDialog::OnKillfocusEditXpt)
	ON_EN_KILLFOCUS(IDC_EDIT_YPT, &CCrxDialog::OnKillfocusEditYpt)
	ON_EN_KILLFOCUS(IDC_EDIT_ZPT, &CCrxDialog::OnKillfocusEditZpt)
	ON_WM_CLOSE()
END_MESSAGE_MAP()


// CCrxDialog message handlers


BOOL CCrxDialog::OnInitDialog()
{
	CAdUiBaseDialog::OnInitDialog();

	// TODO:  Add extra initialization here

	// 设置文本框的默认值
	 
	m_strXPT =_T("0.0");
	m_strYPT = _T("0.0");
	m_strZPT =_T("0.0");
	// 显示初始点的坐标和角度值
	DisplayPoint();


	return TRUE;  // return TRUE unless you set the focus to a control
	// EXCEPTION: OCX Property Pages should return FALSE
}


void CCrxDialog::OnClickedButtonPoint()
{
	// TODO: Add your control notification handler code here
	// 隐藏对话框把控制权交给电子图板
	BeginEditorCommand();
	// 提示用户输入一个点
	crx_point pt;
	if (crxedGetPoint(NULL, _T("\n输入一个点:"), pt) == RTNORM)
	{
		// 如果点有效，继续执行
		CompleteEditorCommand();
		m_strXPT.Format(_T("%.2f"), pt[X]);
		m_strYPT.Format(_T("%.2f"), pt[Y]);
		m_strZPT.Format(_T("%.2f"), pt[Z]);
		// 显示点的坐标
		DisplayPoint();
	}
	else
	{
		// 否则取消命令（包括对话框）
		CancelEditorCommand();
	}

}


void CCrxDialog::OnKillfocusEditXpt()
{
	// TODO: Add your control notification handler code here
	// 获得并更新用户输入的值
	//m_editXPT.Convert();
	m_editXPT.GetWindowText(m_strXPT);

}


void CCrxDialog::OnKillfocusEditYpt()
{
	// TODO: Add your control notification handler code here
	// 获得并更新用户输入的值
	//m_editXPT.Convert();
	m_editXPT.GetWindowText(m_strXPT);

}


void CCrxDialog::OnKillfocusEditZpt()
{
	// TODO: Add your control notification handler code here
	// 获得并更新用户输入的值
	//m_editXPT.Convert();
	m_editXPT.GetWindowText(m_strXPT);

}


void CCrxDialog::DisplayPoint(void)
{
	// 在对话框中显示点的坐标
	m_editXPT.SetWindowText(m_strXPT);
	//m_editXPT.Convert(); // 更新控件和其关联的成员变量
	m_editYPT.SetWindowText(m_strYPT);
	//m_editYPT.Convert();
	m_editZPT.SetWindowText(m_strZPT);
	//m_editZPT.Convert();

}


void CCrxDialog::OnClose()
{
	// TODO: Add your message handler code here and/or call default
	// 在电子图板命令窗口输出选择点的结果
	double x = _ttof(m_strXPT);
	double y = _ttof(m_strYPT);
	double z = _ttof(m_strZPT);
	crxutPrintf(_T("\n选择的点坐标为(%.2f, %.2f, %.2f)."), x, y, z);

	CAdUiBaseDialog::OnClose();
}
